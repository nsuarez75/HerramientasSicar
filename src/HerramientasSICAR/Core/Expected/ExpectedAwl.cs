#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
// AWL que escribe en el PLC el estado esperado de las casillas variantes de un componente, según el modo (degradados,
// tipos de pieza…). Se copia en un segmento AWL encima de la llamada del componente en su FB de layout: así el FB421 /
// FB422 lee en cada ciclo el valor que toca. En el DB esas casillas van vacías; si no se pega, no se diagnostican.
using System.Text;

namespace HerramientasSICAR.Core.Expected;

public static class ExpectedAwl
{
    private const string Indent = "      ";

    // Paso → variantes de ese paso. Los pasos con las mismas variantes van juntos. labels: los contadores de etiquetas del
    // FB de layout, compartidos por todos sus componentes para que ninguna etiqueta se repita al pegarlos en el mismo FB.
    public static string For(LayoutComponent component, IReadOnlyDictionary<int, IReadOnlyList<ExpectedVariant>> steps,
        AwlLabels? labels = null)
    {
        labels ??= new AwlLabels();
        var firstWrite = labels.Writes + 1;
        var firstSkip = labels.Skips + 1;

        var text = new StringBuilder();
        text.AppendLine($"// DiagExpected: estado esperado que depende del modo de \"{component.Target.Member}\" ({component.Target.Db}).");
        if (component.Block != null)
        {
            text.AppendLine($"// Pegar en un segmento AWL encima de su llamada en {component.Block}, segmento {component.Network}.");
        }
        text.AppendLine("// Si no se cumple ninguna condición, el paso queda sin vigilar (' ').");
        var body = new StringBuilder();
        foreach (var group in steps.OrderBy(s => s.Key).GroupBy(s => Key(s.Value), s => s))
        {
            var numbers = group.Select(s => s.Key).ToList();
            var variants = group.First().Value.Where(v => v.Value != ExpectedChars.Empty).ToList();
            var write = Label('W', ++labels.Writes);
            body.AppendLine();
            body.AppendLine("// " + string.Join(", ", numbers.Select(n => "S" + n.ToString("000", CultureInfo.InvariantCulture))));

            string? pending = null;
            foreach (var value in variants.GroupBy(v => v.Value))
            {
                var conjunctions = value.Select(v => v.Conditions).ToList();
                if (conjunctions.Any(c => c.Count == 0))
                {
                    // Sin condiciones: vale siempre y lo que venga detrás no se alcanza.
                    body.AppendLine(Line(pending, "L", Quote(value.Key)));
                    body.AppendLine(Line(null, "JU", write));
                    pending = null;
                    break;
                }
                var skip = Label('M', ++labels.Skips);
                var first = true;
                foreach (var conjunction in conjunctions)
                {
                    if (!first)
                    {
                        body.AppendLine(Indent + "O");
                    }
                    foreach (var (signal, on) in conjunction.OrderBy(c => c.Key, StringComparer.Ordinal))
                    {
                        body.AppendLine(Line(pending, on ? "A" : "AN", signal));
                        pending = null;
                    }
                    first = false;
                }
                body.AppendLine(Line(pending, "JCN", skip));
                body.AppendLine(Line(null, "L", Quote(value.Key)));
                body.AppendLine(Line(null, "JU", write));
                pending = skip;
            }
            body.AppendLine(Line(pending, "L", Quote(ExpectedChars.Empty)));
            pending = write;
            foreach (var number in numbers)
            {
                body.AppendLine(Line(pending, "T", $"{component.Target}.step[{number.ToString(CultureInfo.InvariantCulture)}]"));
                pending = null;
            }
        }
        var used = new List<string>();
        if (labels.Writes >= firstWrite)
        {
            used.Add(Range('W', firstWrite, labels.Writes));
        }
        if (labels.Skips >= firstSkip)
        {
            used.Add(Range('M', firstSkip, labels.Skips));
        }
        if (used.Count > 0)
        {
            text.AppendLine($"// Etiquetas {string.Join(" y ", used)}: no se repiten en los AWL de los demás componentes de este FB.");
        }
        return text.Append(body).ToString();
    }

    private static string Range(char prefix, int from, int to) =>
        from == to ? Label(prefix, from) : Label(prefix, from) + "–" + Label(prefix, to);

    // Línea con la etiqueta delante si la hay: «M001: L     ' '».
    private static string Line(string? label, string instruction, string operand) =>
        (label != null ? (label + ":").PadRight(Indent.Length) : Indent) + instruction.PadRight(6) + operand;

    // Las etiquetas de salto de AWL son de 4 caracteres como mucho.
    private static string Label(char prefix, int number) => number > 999
        ? throw new InvalidOperationException("Más de 999 etiquetas " + prefix + " en un FB de layout.")
        : prefix + number.ToString("000", CultureInfo.InvariantCulture);

    private static string Quote(char value) => "'" + value + "'";

    private static string Key(IReadOnlyList<ExpectedVariant> variants) =>
        string.Join("|", variants.Select(v => v.Value + ":" + string.Join("&",
            v.Conditions.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Value ? "" : "!") + c.Key))).Order(StringComparer.Ordinal));
}

// Contadores de las etiquetas de salto de un FB de layout: W (escribir el valor) y M (saltar a la siguiente condición).
public sealed class AwlLabels
{
    public int Writes;
    public int Skips;
}
