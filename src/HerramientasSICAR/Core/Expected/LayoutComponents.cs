#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
// Componentes del layout de útiles (manual SICAR C18): cada llamada a FB421 (detector de pieza) o FB422 (válvula) desde
// los FB de 07_Diagnosis/10_Layout_Fixture dice qué sensores tiene el componente y en qué miembro de qué DB de estado
// esperado está su configuración. Esa llamada es la asociación que hace el programador; aquí no se adivina por nombres.
using System.Text.RegularExpressions;
using HerramientasSICAR.Core.Lad;

namespace HerramientasSICAR.Core.Expected;

public enum ComponentKind
{
    // Válvula biestable (FB422): sus cilindros se vigilan juntos, en reposo (home) o en trabajo (work).
    Valve,
    // Detector de pieza (FB421).
    PartPresent,
}

// Miembro de un DB de estado esperado: "DiagExpectedStateSeq006_DB"."++X-PP01" → (DiagExpectedStateSeq006_DB, ++X-PP01).
public sealed record ExpectedTarget(string Db, string Member)
{
    public override string ToString() => $"\"{Db}\".\"{Member}\"";
}

public sealed record LayoutComponent(ComponentKind Kind, ExpectedTarget Target)
{
    // Sensores de reposo y de trabajo de una válvula (Z1H…Z8H, Z1W…Z8W), como texto del operando.
    public IReadOnlyList<string> HomeSensors { get; init; } = [];

    public IReadOnlyList<string> WorkSensors { get; init; } = [];

    // Reposo y trabajo de cada cilindro (Z1H con Z1W…): nunca están a 1 a la vez.
    public IReadOnlyList<(string Home, string Work)> Cylinders { get; init; } = [];

    // Entrada de un detector de pieza.
    public string? Sensor { get; init; }

    // Bloque y segmento de la llamada; null si el componente no sale de una llamada (añadido por el usuario).
    public string? Block { get; init; }

    public int Network { get; init; }

    // Orden de la llamada entre las del segmento.
    public int Call { get; init; }

    public int? Sequence => ExpectedStateNames.SequenceOf(Target.Db);

    // Todos los sensores del componente.
    public IEnumerable<string> Sensors => Sensor != null ? [Sensor] : HomeSensors.Concat(WorkSensors);
}

public static class ExpectedStateNames
{
    // DiagExpectedStateSeq006_DB → 6.
    public static int? SequenceOf(string db)
    {
        var match = DbName().Match(db);
        return match.Success ? int.Parse(match.Groups[1].Value) : null;
    }

    public static bool IsExpectedStateDb(string name) => DbName().IsMatch(name);

    // .NET Framework no tiene GeneratedRegex: se crea la primera vez que se usa.
    private static Regex DbName() => _DbName ??= new Regex(@"^DiagExpectedStateSeq(\d+)_DB$", RegexOptions.IgnoreCase);

    private static Regex? _DbName;
}

public static class LayoutReader
{
    // Componentes de todas las llamadas del programa que configuran un estado esperado, en el orden de los bloques.
    public static IReadOnlyList<LayoutComponent> Read(IEnumerable<PlcBlock> blocks)
    {
        var components = new List<LayoutComponent>();
        foreach (var block in blocks)
        {
            foreach (var network in block.Networks)
            {
                for (var i = 0; i < network.Calls.Count; i++)
                {
                    if (Read(network.Calls[i]) is { } component)
                    {
                        components.Add(component with { Block = block.Name, Network = network.Index, Call = i });
                    }
                }
            }
        }
        return components;
    }

    private static LayoutComponent? Read(BlockCall call)
    {
        if (!call.Inputs.TryGetValue("expectedstate", out var expected) || expected.Operand is not { Scope: OperandScope.Global } operand
            || operand.Components.Count != 2 || !ExpectedStateNames.IsExpectedStateDb(operand.Components[0]))
        {
            return null;
        }
        var target = new ExpectedTarget(operand.Components[0], operand.Components[1]);

        if (call.Inputs.TryGetValue("input", out var input))
        {
            return new LayoutComponent(ComponentKind.PartPresent, target) { Sensor = Signal(input) };
        }
        // Z1H…Z8H y Z1W…Z8W cableados a una señal (los que van a FALSE o sin cablear no son cilindros).
        var cylinders = Enumerable.Range(1, 8).Select(i => (Home: Input(call, $"z{i}h"), Work: Input(call, $"z{i}w"))).ToList();
        return new LayoutComponent(ComponentKind.Valve, target)
        {
            HomeSensors = cylinders.Select(c => c.Home).OfType<string>().ToList(),
            WorkSensors = cylinders.Select(c => c.Work).OfType<string>().ToList(),
            Cylinders = cylinders.Where(c => c.Home != null && c.Work != null).Select(c => (c.Home!, c.Work!)).ToList(),
        };
    }

    private static string? Input(BlockCall call, string pin) => call.Inputs.TryGetValue(pin, out var value) ? Signal(value) : null;

    private static string? Signal(LadValue value) =>
        value.Operand is { Scope: OperandScope.Global } operand ? operand.Text : null;
}
