#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
// AWL que escribe en el PLC el estado esperado de las casillas variantes de un componente, según el modo (degradados,
// tipos de pieza…). Va encima de la llamada del componente en su FB de layout: así el FB421 / FB422 lee en cada ciclo el
// valor que toca. En el DB esas casillas van vacías; sin el AWL, no se diagnostican.
// Se genera como lista de instrucciones: de ella sale el texto que se enseña y las instrucciones que se meten en el XML
// del FB de layout (LayoutAwlWriter).
using System.Text;

namespace HerramientasSICAR.Core.Expected;

public enum AwlOperand
{
    None,
    // Señal de una condición de modo, tal como sale en el programa («"X-DegradadosActivos"»).
    Signal,
    // Etiqueta de salto.
    Label,
    // Carácter que se carga.
    Char,
    // Posición del array step del miembro del componente: «"DB"."miembro".step[n]».
    Step,
}

// Una instrucción: etiqueta delante (si la hay), operación y operando.
public sealed record AwlLine(string? Label, string Operation, AwlOperand Kind = AwlOperand.None, string Operand = "", int Step = 0);

public static class ExpectedAwl
{
    private const string Indent = "      ";

    // Comentario con el que empieza el AWL de cada componente; por él se reconoce al volver a generarlo.
    public const string CommentPrefix = "Generacion dinamica de estados del sensor ";

    public static string Comment(LayoutComponent component) => CommentPrefix + component.Target.Member;

    // Paso → variantes de ese paso. Los pasos con las mismas variantes van juntos. labels: las etiquetas del FB de layout,
    // compartidas por todos sus componentes para que ninguna se repita en el FB.
    public static IReadOnlyList<IReadOnlyList<AwlLine>> Groups(LayoutComponent component,
        IReadOnlyDictionary<int, IReadOnlyList<ExpectedVariant>> steps, AwlLabels labels)
    {
        var groups = new List<IReadOnlyList<AwlLine>>();
        foreach (var group in steps.OrderBy(s => s.Key).GroupBy(s => Key(s.Value), s => s))
        {
            var lines = new List<AwlLine>();
            var numbers = group.Select(s => s.Key).ToList();
            var variants = group.First().Value.Where(v => v.Value != ExpectedChars.Empty).ToList();
            var write = labels.Next('W');

            string? pending = null;
            foreach (var value in variants.GroupBy(v => v.Value))
            {
                var conjunctions = value.Select(v => v.Conditions).ToList();
                if (conjunctions.Any(c => c.Count == 0))
                {
                    // Sin condiciones: vale siempre y lo que venga detrás no se alcanza.
                    lines.Add(new AwlLine(pending, "L", AwlOperand.Char, Quote(value.Key)));
                    lines.Add(new AwlLine(null, "JU", AwlOperand.Label, write));
                    pending = null;
                    break;
                }
                var skip = labels.Next('M');
                var first = true;
                foreach (var conjunction in conjunctions)
                {
                    if (!first)
                    {
                        lines.Add(new AwlLine(null, "O"));
                    }
                    foreach (var (signal, on) in conjunction.OrderBy(c => c.Key, StringComparer.Ordinal))
                    {
                        lines.Add(new AwlLine(pending, on ? "A" : "AN", AwlOperand.Signal, signal));
                        pending = null;
                    }
                    first = false;
                }
                lines.Add(new AwlLine(pending, "JCN", AwlOperand.Label, skip));
                lines.Add(new AwlLine(null, "L", AwlOperand.Char, Quote(value.Key)));
                lines.Add(new AwlLine(null, "JU", AwlOperand.Label, write));
                pending = skip;
            }
            lines.Add(new AwlLine(pending, "L", AwlOperand.Char, Quote(ExpectedChars.Empty)));
            pending = write;
            foreach (var number in numbers)
            {
                lines.Add(new AwlLine(pending, "T", AwlOperand.Step, $"{component.Target}.step[{number.ToString(CultureInfo.InvariantCulture)}]", number));
                pending = null;
            }
            groups.Add(lines);
        }
        return groups;
    }

    // El AWL en texto, para copiarlo a mano.
    public static string For(LayoutComponent component, IReadOnlyDictionary<int, IReadOnlyList<ExpectedVariant>> steps,
        AwlLabels? labels = null)
    {
        var text = new StringBuilder();
        text.AppendLine("// " + Comment(component));
        foreach (var group in Groups(component, steps, labels ?? new AwlLabels()))
        {
            text.AppendLine();
            foreach (var line in group)
            {
                text.AppendLine((line.Label != null ? (line.Label + ":").PadRight(Indent.Length) : Indent)
                    + (line.Kind == AwlOperand.None ? line.Operation : line.Operation.PadRight(6) + line.Operand));
            }
        }
        return text.ToString();
    }

    private static string Quote(char value) => "'" + value + "'";

    private static string Key(IReadOnlyList<ExpectedVariant> variants) =>
        string.Join("|", variants.Select(v => v.Value + ":" + string.Join("&",
            v.Conditions.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Value ? "" : "!") + c.Key))).Order(StringComparer.Ordinal));
}

// Etiquetas de salto de un FB de layout: W (escribir el valor) y M (saltar a la siguiente condición), numeradas seguidas
// y saltándose las que el FB ya tiene.
public sealed class AwlLabels
{
    private readonly HashSet<string> _taken;
    private readonly Dictionary<char, int> _counters = [];

    public AwlLabels(IEnumerable<string>? taken = null)
    {
        _taken = new HashSet<string>(taken ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public string Next(char prefix)
    {
        var number = _counters.GetValueOrDefault(prefix);
        string label;
        do
        {
            number++;
            if (number > 999)
            {
                throw new InvalidOperationException("Más de 999 etiquetas " + prefix + " en un FB de layout.");
            }
            label = prefix + number.ToString("000", CultureInfo.InvariantCulture);
        }
        while (_taken.Contains(label));
        _counters[prefix] = number;
        _taken.Add(label);
        return label;
    }
}
