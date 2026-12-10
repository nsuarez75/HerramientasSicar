#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
// Caminos de una condición (ilockAuto, transAuto): cada forma de que conduzca, como lista de señales con el valor que
// tienen que tener. Se descartan los caminos imposibles: los que piden una señal a 1 y a 0, y los que piden a la vez el
// reposo y el trabajo de un mismo actuador (si un paso exige «YA-H» en serie, la rama de una marca que pide «YA-W» no se
// da nunca en ese paso).
// Las marcas que llevan a sensores del layout («PresenciaOK», «WeldPos», «YA-H») se sustituyen por sus condiciones de
// activación, como en Sincro Checker; negadas no, porque «NO PresenciaOK» no dice qué sensor falta. Las que no llevan a
// ningún sensor («DegradadosActivos», «TC-…-FP») se quedan como están: son condiciones de modo, y si el estado esperado
// depende de ellas se escribe en el PLC según el modo.
using HerramientasSICAR.Core.Lad;
using HerramientasSICAR.Core.Sicar;

namespace HerramientasSICAR.Core.Expected;

// Un camino: señal (texto del operando) → valor que exige.
public sealed class ConditionPath
{
    public static readonly ConditionPath True = new(new Dictionary<string, bool>(StringComparer.Ordinal));

    public ConditionPath(IReadOnlyDictionary<string, bool> signals)
    {
        Signals = signals;
    }

    public IReadOnlyDictionary<string, bool> Signals { get; }

    // Los dos caminos a la vez; null si se contradicen o piden a 1 las dos posiciones de un actuador.
    public ConditionPath? And(ConditionPath other, SignalModel model)
    {
        var merged = new Dictionary<string, bool>((IDictionary<string, bool>)Signals, StringComparer.Ordinal);
        foreach (var (signal, value) in other.Signals)
        {
            if (merged.TryGetValue(signal, out var previous) && previous != value)
            {
                return null;
            }
            merged[signal] = value;
        }
        foreach (var (signal, value) in other.Signals)
        {
            if (value && model.Counterparts(signal).Any(c => merged.TryGetValue(c, out var on) && on))
            {
                return null;
            }
        }
        return new ConditionPath(merged);
    }
}

// Qué señales se sustituyen por sus condiciones de activación: las marcas de una sola bobina que llevan a algún sensor.
public sealed class SignalModel
{
    // Niveles de sustitución de marcas, los mismos que usa Sincro Checker.
    public const int MaxDepth = 10;

    private readonly Dictionary<string, bool> _leadsToSensor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _cylinders = new(StringComparer.Ordinal);

    public SignalModel(IReadOnlyDictionary<string, LadExpression> definitions, IEnumerable<LayoutComponent> components)
    {
        Definitions = definitions;
        var list = components.ToList();
        Sensors = new HashSet<string>(list.SelectMany(c => c.Sensors), StringComparer.Ordinal);
        // Una llamada mal cableada con el mismo sensor en Z1H y Z1W no hace contrarias a la señal consigo misma: si no, todo
        // camino que la pidiera sería imposible y el paso entero se quedaría sin calcular. Se avisa en la secuencia.
        foreach (var (home, work) in list.SelectMany(c => c.Cylinders).Where(c => c.Home != c.Work))
        {
            Add(home, work);
            Add(work, home);
        }
    }

    // Señales que nunca están a 1 a la vez que esta: la otra posición del cilindro (Z1H/Z1W de la llamada de layout) o
    // del actuador (convenio «…-YA-H»/«…-YA-W»).
    public IEnumerable<string> Counterparts(string signal)
    {
        if (_cylinders.TryGetValue(signal, out var cylinder))
        {
            foreach (var other in cylinder)
            {
                yield return other;
            }
        }
        if (ActuatorSignals.Counterpart(signal) is { } named)
        {
            yield return named;
        }
    }

    private void Add(string signal, string other)
    {
        if (!_cylinders.TryGetValue(signal, out var list))
        {
            _cylinders[signal] = list = [];
        }
        list.Add(other);
    }

    public IReadOnlyDictionary<string, LadExpression> Definitions { get; }

    public IReadOnlySet<string> Sensors { get; }

    // La señal tiene definición y en ella sale (hasta MaxDepth niveles) algún sensor.
    public bool Expands(string signal) => Definitions.ContainsKey(signal) && LeadsToSensor(signal, 0);

    private bool LeadsToSensor(string signal, int depth)
    {
        if (Sensors.Contains(signal))
        {
            return true;
        }
        if (_leadsToSensor.TryGetValue(signal, out var known))
        {
            return known;
        }
        if (depth >= MaxDepth || !Definitions.TryGetValue(signal, out var definition))
        {
            return false;
        }
        // Mientras se calcula cuenta como que no, para no entrar en bucle si una marca se define a través de sí misma.
        _leadsToSensor[signal] = false;
        var result = definition.Leaves().OfType<ContactExpression>().Any(c => LeadsToSensor(c.Operand.Text, depth + 1));
        _leadsToSensor[signal] = result;
        return result;
    }
}

public static class ConditionPaths
{
    // Más caminos que estos y la condición no se analiza (no pasa en las secuencias, pero no se deja colgada la app).
    public const int MaxPaths = 4096;

    // Caminos posibles de la condición; null si salen demasiados.
    public static IReadOnlyList<ConditionPath>? Of(LadExpression condition, SignalModel model)
    {
        try
        {
            return Paths(condition, model, 0, []);
        }
        catch (TooManyPathsException)
        {
            return null;
        }
    }

    private static List<ConditionPath> Paths(LadExpression expression, SignalModel model, int depth, HashSet<string> expanding) =>
        expression switch
        {
            ContactExpression contact => Contact(contact, model, depth, expanding),
            SeriesExpression series => series.Items.Aggregate(new List<ConditionPath> { ConditionPath.True },
                (paths, item) => Series(paths, Paths(item, model, depth, expanding), model)),
            ParallelExpression parallel => Limit(parallel.Items.SelectMany(i => Paths(i, model, depth, expanding)).ToList()),
            NotExpression not => Negated(not.Inner, model, depth, expanding),
            Unconnected => [],
            // Barra, comparaciones, flancos, cajas…: no son sensores ni condiciones de modo que se puedan escribir.
            _ => [ConditionPath.True],
        };

    // Un contacto exige su señal; si es una marca que lleva a sensores, además lo que exigen sus condiciones.
    // Una marca negada no se sustituye: «NO PresenciaOK» o «NO WeldPos» (aún no han llegado todos) no dice en qué estado
    // está cada sensor, y sustituirla multiplicaría los caminos sin decir nada.
    private static List<ConditionPath> Contact(ContactExpression contact, SignalModel model, int depth, HashSet<string> expanding)
    {
        var signal = contact.Operand.Text;
        var own = new List<ConditionPath>
        {
            new(new Dictionary<string, bool>(StringComparer.Ordinal) { [signal] = !contact.Negated }),
        };
        if (contact.Negated || depth >= SignalModel.MaxDepth || expanding.Contains(signal) || !model.Expands(signal))
        {
            return own;
        }
        var inner = new HashSet<string>(expanding, StringComparer.Ordinal) { signal };
        return Series(own, Paths(model.Definitions[signal], model, depth + 1, inner), model);
    }

    // NO (a Y b) = NO a O NO b, NO (a O b) = NO a Y NO b.
    private static List<ConditionPath> Negated(LadExpression inner, SignalModel model, int depth, HashSet<string> expanding) => inner switch
    {
        ContactExpression contact => Contact(contact with { Negated = !contact.Negated }, model, depth, expanding),
        SeriesExpression series => Paths(LadExpression.Parallel(series.Items.Select(LadExpression.Not)), model, depth, expanding),
        ParallelExpression parallel => Paths(LadExpression.Series(parallel.Items.Select(LadExpression.Not)), model, depth, expanding),
        NotExpression not => Paths(not.Inner, model, depth, expanding),
        _ => [ConditionPath.True],
    };

    // Cada camino de la izquierda con cada uno de la derecha, sin los que se contradicen.
    private static List<ConditionPath> Series(List<ConditionPath> left, List<ConditionPath> right, SignalModel model)
    {
        var result = new List<ConditionPath>();
        foreach (var a in left)
        {
            foreach (var b in right)
            {
                if (a.And(b, model) is { } path)
                {
                    result.Add(path);
                }
            }
            Limit(result);
        }
        return result;
    }

    private static List<ConditionPath> Limit(List<ConditionPath> paths) =>
        paths.Count > MaxPaths ? throw new TooManyPathsException() : paths;

    private sealed class TooManyPathsException : Exception
    {
    }
}
