#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
// Escaneo de DiagExpected: por cada secuencia, los componentes de su DB de estado esperado (de las llamadas de layout y
// los que ya tiene el DB), el valor calculado en cada paso automático, el que tiene hoy el DB, y los sensores que usa la
// secuencia sin objeto de layout. Los DB de estado esperado son los del estándar: si falta uno, se avisa y no se crea.
using System.Text.RegularExpressions;
using HerramientasSICAR.Core.Lad;
using HerramientasSICAR.Core.Programs;
using HerramientasSICAR.Core.Sicar;

namespace HerramientasSICAR.Core.Expected;

// Un miembro del DB de estado esperado.
public sealed record ExpectedRow(string Member, ComponentKind Kind)
{
    // Llamadas de layout que configuran este miembro. Más de una es un error de configuración: el diagnóstico de los dos
    // componentes se mezcla. Ninguna: el miembro está en el DB pero nadie lo usa, o lo ha añadido el usuario.
    public IReadOnlyList<LayoutComponent> Calls { get; init; } = [];

    // Componente con el que se calcula (la primera llamada o el añadido por el usuario); null si no se puede calcular.
    public LayoutComponent? Component { get; init; }

    // Paso automático → valor calculado. Sin componente, el del DB actual (se conserva).
    public IReadOnlyDictionary<int, ExpectedCell> Calculated { get; init; } = new Dictionary<int, ExpectedCell>();

    // Valores que tiene hoy el DB en todas sus posiciones (sin los vacíos).
    public IReadOnlyDictionary<int, char> Current { get; init; } = new Dictionary<int, char>();

    public bool InDb { get; init; }

    public bool IsDuplicated => Calls.Count > 1;

    // En el DB pero sin llamada de layout que lo use.
    public bool IsUnused => InDb && Calls.Count == 0 && Component == null;
}

// Sensor o válvula que vigila la secuencia y que no tiene objeto de layout: el usuario puede añadirlo al DB.
public sealed record UnlinkedSignal(string Signal, LayoutComponent Component);

public sealed record ExpectedSequence(int Sequence, string DbName)
{
    public SequenceBlock? Block { get; init; }

    public ExpectedStateDb? Db { get; init; }

    // Pasos que se diagnostican, en el orden del FB.
    public IReadOnlyList<SequenceStep> Steps { get; init; } = [];

    public IReadOnlyList<ExpectedRow> Rows { get; init; } = [];

    public IReadOnlyList<UnlinkedSignal> Unlinked { get; init; } = [];
}

public static class ExpectedScan
{
    public static IReadOnlyList<ExpectedSequence> Run(PlcProgram program, IEnumerable<ExpectedStateDb> dbs)
    {
        var components = LayoutReader.Read(program.Blocks);
        var model = new SignalModel(program.Definitions, components);
        return Run(program, dbs, components, model);
    }

    // Modelo de señales del programa: qué marcas se sustituyen y qué sensores son de componentes del layout.
    public static SignalModel ModelOf(PlcProgram program) => new(program.Definitions, LayoutReader.Read(program.Blocks));

    private static IReadOnlyList<ExpectedSequence> Run(PlcProgram program, IEnumerable<ExpectedStateDb> dbs,
        IReadOnlyList<LayoutComponent> components, SignalModel model)
    {
        var byDb = dbs.Where(d => d.Sequence != null)
            .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var sequences = program.Sequences.ToDictionary(s => s.Sequence);

        var numbers = components.Select(c => c.Sequence).OfType<int>()
            .Concat(byDb.Values.Where(d => d.Members.Any(m => !IsPlaceholder(m))).Select(d => d.Sequence!.Value))
            .Distinct()
            .Order();

        var result = new List<ExpectedSequence>();
        foreach (var number in numbers)
        {
            var own = components.Where(c => c.Sequence == number).ToList();
            var dbName = own.Select(c => c.Target.Db).FirstOrDefault() ?? DbName(number);
            byDb.TryGetValue(dbName, out var db);
            sequences.TryGetValue(number, out var block);
            var steps = block != null ? ExpectedStateCalculator.AutomaticSteps(block) : [];

            var rows = new List<ExpectedRow>();
            foreach (var member in own.Select(c => c.Target.Member).Concat(db?.Members.Where(m => !IsPlaceholder(m)) ?? []).Distinct(StringComparer.Ordinal))
            {
                var calls = own.Where(c => c.Target.Member == member).ToList();
                rows.Add(Row(member, calls, db, steps, model));
            }

            result.Add(new ExpectedSequence(number, dbName)
            {
                Block = block,
                Db = db,
                Steps = steps,
                Rows = Ordered(rows, db),
                Unlinked = block == null ? [] : Unlinked(steps, components, rows, model, dbName),
            });
        }
        return result;
    }

    // Fila de un componente que añade el usuario (de la lista de sensores sin layout).
    public static ExpectedRow Added(LayoutComponent component, ExpectedSequence sequence, SignalModel model) =>
        new(component.Target.Member, component.Kind)
        {
            Component = component,
            Calculated = Calculate(component, sequence.Steps, model),
        };

    public static string DbName(int sequence) => $"DiagExpectedStateSeq{sequence:000}_DB";

    // Miembros de plantilla del DB estándar sin usar («Valve#», «PartPresent#»): no son componentes y no se tocan.
    public static bool IsPlaceholder(string member) => member.EndsWith("#", StringComparison.Ordinal);

    private static ExpectedRow Row(string member, IReadOnlyList<LayoutComponent> calls, ExpectedStateDb? db, IReadOnlyList<SequenceStep> steps,
        SignalModel model)
    {
        var current = db?.Values(member) ?? new Dictionary<int, char>();
        var component = calls.FirstOrDefault();
        var kind = component?.Kind ?? ComponentNames.KindOf(member);
        var calculated = component != null
            ? Calculate(component, steps, model)
            : steps.Where(s => current.ContainsKey(s.Number))
                .ToDictionary(s => s.Number, s => new ExpectedCell(current[s.Number], ExpectedOrigin.Kept));
        return new ExpectedRow(member, kind)
        {
            Calls = calls,
            Component = component,
            Calculated = calculated,
            Current = current,
            InDb = db?.HasMember(member) == true,
        };
    }

    private static Dictionary<int, ExpectedCell> Calculate(LayoutComponent component, IReadOnlyList<SequenceStep> steps, SignalModel model) =>
        steps.Select(s => (s.Number, Cell: ExpectedStateCalculator.Calculate(component, s, model)))
            .Where(x => x.Cell.Origin != ExpectedOrigin.None)
            .ToDictionary(x => x.Number, x => x.Cell);

    // Primero las válvulas y luego los detectores; dentro de cada tipo, en el orden del DB y después los nuevos.
    private static List<ExpectedRow> Ordered(List<ExpectedRow> rows, ExpectedStateDb? db)
    {
        var order = db?.Members.Select((m, i) => (m, i)).ToDictionary(x => x.m, x => x.i, StringComparer.Ordinal)
            ?? new Dictionary<string, int>(StringComparer.Ordinal);
        return rows.Select((r, i) => (Row: r, Index: order.TryGetValue(r.Member, out var position) ? position : order.Count + i))
            .OrderBy(x => x.Row.Kind == ComponentKind.Valve ? 0 : 1)
            .ThenBy(x => x.Index)
            .Select(x => x.Row)
            .ToList();
    }

    // Detectores de pieza y válvulas que vigila algún paso automático y que no son de ningún componente del layout (de
    // esta secuencia ni de otra) ni miembros del DB.
    private static List<UnlinkedSignal> Unlinked(IReadOnlyList<SequenceStep> steps, IReadOnlyList<LayoutComponent> components,
        IReadOnlyList<ExpectedRow> rows, SignalModel model, string dbName)
    {
        var members = new HashSet<string>(components.Select(c => c.Target.Member).Concat(rows.Select(r => r.Member)), StringComparer.Ordinal);

        var result = new List<UnlinkedSignal>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            foreach (var section in new[] { SectionKind.IlockAuto, SectionKind.TransAuto })
            {
                if (!step.Sections.TryGetValue(section, out var condition))
                {
                    continue;
                }
                var signals = ConditionPaths.Of(condition, model)?.SelectMany(p => p.Signals.Keys).Distinct(StringComparer.Ordinal) ?? [];
                foreach (var signal in signals)
                {
                    // Un sensor del layout, o una marca que lleva a ellos, ya es de un componente.
                    if (model.Sensors.Contains(signal) || model.Expands(signal) || ComponentNames.FromSignal(signal, dbName) is not { } component
                        || members.Contains(component.Target.Member) || !seen.Add(component.Target.Member))
                    {
                        continue;
                    }
                    result.Add(new UnlinkedSignal(signal, component));
                }
            }
        }
        return result;
    }

}

// Convenios de nombres SICAR para reconocer componentes que no tienen llamada de layout.
public static class ComponentNames
{
    // "++X-PP01" es un detector de pieza; "++X-YA-H"/"++X-YA-W" el reposo/trabajo de la válvula "++X-YA".
    public static LayoutComponent? FromSignal(string signal, string dbName)
    {
        var name = signal.Trim('"');
        if (signal.Count(c => c == '"') != 2)
        {
            // Solo variables de la tabla de PLC, no miembros de DB.
            return null;
        }
        if (PartPresent().IsMatch(name))
        {
            return new LayoutComponent(ComponentKind.PartPresent, new ExpectedTarget(dbName, name)) { Sensor = signal };
        }
        var valve = ValvePosition().Match(name);
        if (valve.Success)
        {
            var member = valve.Groups[1].Value;
            return new LayoutComponent(ComponentKind.Valve, new ExpectedTarget(dbName, member))
            {
                HomeSensors = [$"\"{member}-H\""],
                WorkSensors = [$"\"{member}-W\""],
            };
        }
        return null;
    }

    // Tipo de un miembro del DB sin llamada, por su nombre.
    public static ComponentKind KindOf(string member) =>
        PartPresent().IsMatch(member) ? ComponentKind.PartPresent : ComponentKind.Valve;

    // .NET Framework no tiene GeneratedRegex: se crean la primera vez que se usan.
    private static Regex PartPresent() => _PartPresent ??= new Regex(@"-PP\d+$", RegexOptions.IgnoreCase);

    private static Regex ValvePosition() => _ValvePosition ??= new Regex(@"^(.+-Y[A-Z]{1,2})-[HW]$");

    private static Regex? _PartPresent;
    private static Regex? _ValvePosition;
}
