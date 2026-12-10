#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
// Estado esperado de un componente en cada paso automático de su secuencia (manual SICAR C18, 3.4.2): el estado de sus
// sensores tal como lo vigila el paso en ilockAuto (estado) y en transAuto (tránsito). Si el paso vigila el componente
// en los dos, manda transAuto, que es lo que espera para avanzar: el actuador que se mueve en el paso lleva su estado
// destino negado en ilockAuto y el mismo estado en transAuto. Si ilockAuto ya lo exige en ese estado, no hay tránsito
// y vale el estado de ilockAuto. El PERM no cuenta: son condiciones comunes a todos los
// pasos, no el estado del útil en uno. Los pasos manuales (los que programan limitManual) no se diagnostican.
using HerramientasSICAR.Core.Sicar;

namespace HerramientasSICAR.Core.Expected;

public static class ExpectedChars
{
    // Sin vigilar.
    public const char Empty = ' ';

    // Válvula: reposo y trabajo de todos sus cilindros, en ilockAuto (minúscula) o en transAuto (mayúscula).
    public const char Home = 'h';
    public const char Work = 'w';
    public const char ToHome = 'H';
    public const char ToWork = 'W';

    // Detector de pieza: estado en ilockAuto, flanco en transAuto.
    public const char On = '1';
    public const char Off = '0';
    public const char Rising = '+';
    public const char Falling = '-';

    // Valores que acepta cada tipo de componente, en el orden en que se ofrecen.
    public static IReadOnlyList<char> For(ComponentKind kind) => kind == ComponentKind.Valve
        ? [Home, Work, ToHome, ToWork, Empty]
        : [On, Off, Rising, Falling, Empty];

    public static bool IsValid(ComponentKind kind, char value) => For(kind).Contains(value);

    // Estado en el que acaba un tránsito (H → h, W → w, + → 1, - → 0); los estados se quedan igual.
    public static char StateOf(char value) => value switch
    {
        ToHome => Home,
        ToWork => Work,
        Rising => On,
        Falling => Off,
        _ => value,
    };
}

// De dónde sale el valor calculado de una casilla.
public enum ExpectedOrigin
{
    // El paso no vigila el componente.
    None,
    // El paso lo exige siempre.
    Logic,
    // Solo lo exigen algunas ramas en paralelo (todas con el mismo valor): hay que revisarlo.
    Branch,
    // Depende de condiciones de modo (degradados, tipos de pieza…): en el DB va vacío y se escribe en el PLC con AWL.
    Variant,
    // Cambia según otras cosas que no son condiciones de modo: se deja vacío.
    Conflict,
    // El paso exige solo algunos cilindros de la válvula: se deja vacío.
    Partial,
    // Miembro sin llamada de layout: no se puede calcular y se conserva el valor del DB.
    Kept,
}

// Valor de una casilla variante en un modo: las condiciones de modo (señal → valor) y el carácter que toca.
public sealed record ExpectedVariant(IReadOnlyDictionary<string, bool> Conditions, char Value);

public sealed record ExpectedCell(char Value, ExpectedOrigin Origin)
{
    public static readonly ExpectedCell Empty = new(ExpectedChars.Empty, ExpectedOrigin.None);

    // Solo en las variantes.
    public IReadOnlyList<ExpectedVariant> Variants { get; init; } = [];

    public bool NeedsReview => Origin is ExpectedOrigin.Branch or ExpectedOrigin.Variant or ExpectedOrigin.Conflict or ExpectedOrigin.Partial;

    public bool HasValue => Origin is ExpectedOrigin.Logic or ExpectedOrigin.Branch or ExpectedOrigin.Variant;
}

public static class ExpectedStateCalculator
{
    // Pasos que se diagnostican: los automáticos (los manuales programan limitManual).
    public static IReadOnlyList<SequenceStep> AutomaticSteps(SequenceBlock sequence) =>
        sequence.Steps.Where(s => !s.Sections.ContainsKey(SectionKind.LimitManual)).ToList();

    public static ExpectedCell Calculate(LayoutComponent component, SequenceStep step, SignalModel model)
    {
        var transition = Cell(component, step, SectionKind.TransAuto, model);
        var state = Cell(component, step, SectionKind.IlockAuto, model);
        // Si ilockAuto ya lo exige en la posición a la que «va» según transAuto, el componente ya está allí: no hay
        // tránsito (p. ej. una marca sumario del trans que, por una rama, vuelve a pedir la válvula en trabajo).
        // No si algún camino de ilockAuto lo pide negado: así se programa el actuador que tiene que moverse a ese estado.
        if (transition.HasValue && state.HasValue && state.Value != ExpectedChars.Empty
            && ExpectedChars.StateOf(transition.Value) == state.Value
            && !IlockNegates(component, step, state.Value, model))
        {
            return state;
        }
        if (transition.HasValue)
        {
            return transition;
        }
        if (state.HasValue)
        {
            return state;
        }
        // Ninguno da un valor; si alguno no estaba claro, se dice para revisarlo.
        return transition.Origin != ExpectedOrigin.None ? transition : state;
    }

    // ¿Pide algún camino de ilockAuto el componente fuera del estado dado? Para la válvula, un sensor de esa posición a 0
    // o su marca «…-YA-W» / «…-YA-H» negada; para el detector, su sensor al contrario.
    private static bool IlockNegates(LayoutComponent component, SequenceStep step, char state, SignalModel model)
    {
        if (!step.Sections.TryGetValue(SectionKind.IlockAuto, out var condition) || ConditionPaths.Of(condition, model) is not { } paths)
        {
            return false;
        }
        if (component.Kind == ComponentKind.PartPresent)
        {
            var on = state == ExpectedChars.On;
            return component.Sensor != null && paths.Any(p => p.Signals.TryGetValue(component.Sensor, out var value) && value != on);
        }
        var work = state == ExpectedChars.Work;
        var sensors = work ? component.WorkSensors : component.HomeSensors;
        var position = work ? "W" : "H";
        return paths.Any(p => p.Signals.Any(s => !s.Value && (sensors.Contains(s.Key) || IsPositionMarker(component, s.Key, position))));
    }

    // «"…-YA-W"» de la válvula «…-YA».
    private static bool IsPositionMarker(LayoutComponent component, string signal, string position)
    {
        var match = ActuatorSignals.HomeWork().Match(signal.Trim('"'));
        return match.Success && match.Groups[2].Value.Equals(position, StringComparison.OrdinalIgnoreCase)
            && match.Groups[1].Value.Equals(component.Target.Member, StringComparison.Ordinal);
    }

    private static ExpectedCell Cell(LayoutComponent component, SequenceStep step, SectionKind section, SignalModel model)
    {
        if (!step.Sections.TryGetValue(section, out var condition))
        {
            return ExpectedCell.Empty;
        }
        var paths = ConditionPaths.Of(condition, model);
        if (paths == null)
        {
            return new ExpectedCell(ExpectedChars.Empty, ExpectedOrigin.Conflict);
        }
        var transition = section == SectionKind.TransAuto;
        var values = paths.Select(p => component.Kind == ComponentKind.PartPresent
                ? PartPresent(component, p, transition)
                : Valve(component, p, transition))
            .ToList();
        return Combine(paths, values, model);
    }

    // Lo que pide un camino al detector de pieza.
    private static PathValue PartPresent(LayoutComponent component, ConditionPath path, bool transition)
    {
        if (component.Sensor == null || !path.Signals.TryGetValue(component.Sensor, out var on))
        {
            return PathValue.None;
        }
        return new PathValue(transition
            ? on ? ExpectedChars.Rising : ExpectedChars.Falling
            : on ? ExpectedChars.On : ExpectedChars.Off, false);
    }

    // La secuencia vigila la válvula entera: todos sus sensores de reposo a 1 (reposo) o todos los de trabajo (trabajo).
    // Un sensor a 0 («NO YA-W») no dice en qué posición está, así que no cuenta.
    private static PathValue Valve(LayoutComponent component, ConditionPath path, bool transition)
    {
        int Active(IReadOnlyList<string> sensors) => sensors.Count(s => path.Signals.TryGetValue(s, out var on) && on);
        var home = Active(component.HomeSensors);
        var work = Active(component.WorkSensors);
        var homeAll = home > 0 && home == component.HomeSensors.Count;
        var workAll = work > 0 && work == component.WorkSensors.Count;
        if (homeAll && !workAll)
        {
            return new PathValue(transition ? ExpectedChars.ToHome : ExpectedChars.Home, false);
        }
        if (workAll && !homeAll)
        {
            return new PathValue(transition ? ExpectedChars.ToWork : ExpectedChars.Work, false);
        }
        return new PathValue(null, home + work > 0);
    }

    // Junta lo que pide cada camino:
    // - todos lo mismo → Logic; algunos lo mismo y el resto nada → Branch;
    // - valores distintos que solo dependen de condiciones de modo → Variant; si no → Conflict.
    private static ExpectedCell Combine(IReadOnlyList<ConditionPath> paths, IReadOnlyList<PathValue> values, SignalModel model)
    {
        var asked = values.Where(v => v.Value != null).Select(v => v.Value!.Value).Distinct().ToList();
        if (asked.Count == 0)
        {
            return values.Any(v => v.Partial) ? new ExpectedCell(ExpectedChars.Empty, ExpectedOrigin.Partial) : ExpectedCell.Empty;
        }
        if (asked.Count == 1)
        {
            return new ExpectedCell(asked[0], values.All(v => v.Value != null) ? ExpectedOrigin.Logic : ExpectedOrigin.Branch);
        }
        return Variants(paths, values, model) is { } variants
            ? new ExpectedCell(ExpectedChars.Empty, ExpectedOrigin.Variant) { Variants = variants }
            : new ExpectedCell(ExpectedChars.Empty, ExpectedOrigin.Conflict);
    }

    // Condiciones de modo: las señales que no son sensores (ni por la llamada de layout ni por su nombre, «-PP01»,
    // «-YA-H») ni llevan a ellos, y que no valen lo mismo en todos los caminos.
    // Hay variante si dos caminos que piden valores distintos se distinguen siempre por alguna de ellas (uno la pide a 1
    // y el otro a 0); si no, el valor depende de algo más y no se puede escribir según el modo. Un camino que no vigila el
    // componente no choca con otro que sí: dentro de un modo es el caso «de rama». Solo da « » (sin vigilar) en los modos
    // en los que ningún camino lo vigila.
    private static List<ExpectedVariant>? Variants(IReadOnlyList<ConditionPath> paths, IReadOnlyList<PathValue> values, SignalModel model)
    {
        var modeSignals = paths.SelectMany(p => p.Signals.Keys).Distinct(StringComparer.Ordinal)
            .Where(s => !model.Sensors.Contains(s) && !model.Expands(s) && ComponentNames.FromSignal(s, "") == null)
            .Where(s => !SameInAll(paths, s))
            .ToList();

        var modes = paths.Select((p, i) => new ExpectedVariant(
                modeSignals.Where(p.Signals.ContainsKey).ToDictionary(s => s, s => p.Signals[s], StringComparer.Ordinal),
                values[i].Value ?? ExpectedChars.Empty))
            .ToList();
        var watched = modes.Where(m => m.Value != ExpectedChars.Empty).ToList();
        for (var a = 0; a < watched.Count; a++)
        {
            for (var b = a + 1; b < watched.Count; b++)
            {
                if (watched[a].Value != watched[b].Value && !Exclusive(watched[a].Conditions, watched[b].Conditions))
                {
                    return null;
                }
            }
        }
        var unwatched = modes.Where(m => m.Value == ExpectedChars.Empty && watched.All(w => Exclusive(w.Conditions, m.Conditions)));
        return Simplify(watched.Concat(unwatched));
    }

    // Quita las variantes repetidas y las que sobran porque otra con el mismo valor pide menos condiciones
    // («'1' si A» hace innecesaria «'1' si A Y B»).
    private static List<ExpectedVariant> Simplify(IEnumerable<ExpectedVariant> variants)
    {
        var distinct = variants.GroupBy(v => Key(v.Conditions) + "→" + v.Value).Select(g => g.First()).ToList();
        return distinct
            .Where(v => !distinct.Any(o => !ReferenceEquals(o, v) && o.Value == v.Value && o.Conditions.Count < v.Conditions.Count
                && o.Conditions.All(c => v.Conditions.TryGetValue(c.Key, out var value) && value == c.Value)))
            .ToList();
    }

    private static bool SameInAll(IReadOnlyList<ConditionPath> paths, string signal)
    {
        bool? first = null;
        foreach (var path in paths)
        {
            if (!path.Signals.TryGetValue(signal, out var value) || (first != null && first != value))
            {
                return false;
            }
            first = value;
        }
        return true;
    }

    private static bool Exclusive(IReadOnlyDictionary<string, bool> a, IReadOnlyDictionary<string, bool> b) =>
        a.Any(x => b.TryGetValue(x.Key, out var other) && other != x.Value);

    private static string Key(IReadOnlyDictionary<string, bool> conditions) =>
        string.Join("&", conditions.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Value ? "" : "!") + c.Key));

    // Lo que pide un camino al componente. Partial: pide algunos cilindros de la válvula, no todos.
    private readonly record struct PathValue(char? Value, bool Partial)
    {
        public static readonly PathValue None = new(null, false);
    }
}
