#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
// Mete el AWL de las casillas variantes en el FB de layout, justo antes de la llamada de cada componente y en su misma
// red AWL (los FB de layout llevan sus llamadas en redes AWL). Lo demás del FB no se toca. Cada AWL empieza con el
// comentario «Generacion dinamica de estados del sensor X» y acaba con una línea vacía: al volver a generar, se quitan
// todos los que haya y se ponen los nuevos, así que repetirlo no duplica nada y el de un componente sin variantes se va.
using System.Xml.Linq;

namespace HerramientasSICAR.Core.Expected;

// AWL de un componente: paso → variantes.
public sealed record LayoutAwl(LayoutComponent Component, IReadOnlyDictionary<int, IReadOnlyList<ExpectedVariant>> Steps);

public static class LayoutAwlWriter
{
    // Los XML de los bloques con esos nombres en una carpeta exportada (y sus subcarpetas). Los archivos llevan el nombre
    // del bloque al final («CallLayoutFixture28_FB.xml», «FB1412_CallLayoutFixture02_FB.xml»): solo se abren esos.
    public static Dictionary<string, XDocument> ReadBlocks(string folder, IEnumerable<string> names)
    {
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder, "*.xml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            if (!wanted.Any(n => fileName.EndsWith(n, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var document = XDocument.Load(file);
            var name = document.Descendants().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal))?
                .Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList")?
                .Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;
            if (name != null && wanted.Contains(name))
            {
                result[name] = document;
            }
        }
        return result;
    }

    // ¿Tiene ya el FB algún AWL generado? Al volver a generar sin variantes hay que quitarlo.
    public static bool HasGenerated(XDocument block) =>
        block.Descendants().Where(IsStatement).Any(s => Token(s) == "COMMENT"
            && CommentOf(s)?.Trim().StartsWith(ExpectedAwl.CommentPrefix.Trim(), StringComparison.Ordinal) == true);

    public static string ToXml(XDocument block) =>
        (block.Declaration?.ToString() ?? "<?xml version=\"1.0\" encoding=\"utf-8\"?>") + Environment.NewLine + block.ToString();

    // Etiquetas que el FB ya usa fuera de lo generado: los AWL nuevos no las repiten.
    public static IReadOnlyList<string> TakenLabels(XDocument block)
    {
        var copy = new XDocument(block);
        RemoveGenerated(copy);
        return copy.Descendants().Where(e => e.Name.LocalName == "LabelDeclaration")
            .SelectMany(d => d.Elements().Where(e => e.Name.LocalName == "Label"))
            .Select(l => (string?)l.Attribute("Name")).OfType<string>().ToList();
    }

    // Las mismas etiquetas que pondrá Apply, en el mismo orden, para enseñar el AWL de un componente: los del FB por
    // orden de llamada, saltándose las que el FB ya tiene.
    public static IEnumerable<LayoutAwl> InCallOrder(IEnumerable<LayoutAwl> components) =>
        components.OrderBy(c => c.Component.Network).ThenBy(c => c.Component.Call);

    // Devuelve una copia del FB con el AWL de cada componente (de este FB) antes de su llamada. problems: los componentes
    // que no se han podido meter y por qué; los demás se meten igual.
    public static XDocument Apply(XDocument block, IEnumerable<LayoutAwl> components, List<string> problems)
    {
        var result = new XDocument(block);
        RemoveGenerated(result);
        var labels = new AwlLabels(TakenLabels(result));
        foreach (var awl in InCallOrder(components))
        {
            var groups = ExpectedAwl.Groups(awl.Component, awl.Steps, labels);
            if (groups.Count == 0)
            {
                continue;
            }
            var call = FindCall(result, awl.Component.Target);
            if (call == null)
            {
                problems.Add(L.T("{0}: no se encuentra su llamada en una red AWL de {1}.", awl.Component.Target.Member, awl.Component.Block ?? "?"));
                continue;
            }
            try
            {
                Insert(call, awl.Component, groups);
            }
            catch (NotSupportedException e)
            {
                problems.Add(L.T("{0}: no se sabe escribir el operando {1} en el XML; copia su AWL a mano.", awl.Component.Target.Member, e.Message));
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ Buscar

    private static bool IsStatement(XElement e) => e.Name.LocalName == "StlStatement";

    private static string Token(XElement statement) =>
        (string?)statement.Elements().FirstOrDefault(e => e.Name.LocalName == "StlToken")?.Attribute("Text") ?? "";

    private static string? CommentOf(XElement statement) =>
        statement.Descendants().FirstOrDefault(e => e.Name.LocalName == "LineComment")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value;

    // La sentencia CALL cuya entrada expectedState es el miembro del componente.
    private static XElement? FindCall(XDocument block, ExpectedTarget target) =>
        block.Descendants().Where(IsStatement).Where(s => Token(s) == "CALL").FirstOrDefault(s =>
        {
            var parameter = s.Descendants().FirstOrDefault(e => e.Name.LocalName == "Parameter"
                && string.Equals((string?)e.Attribute("Name"), "expectedState", StringComparison.OrdinalIgnoreCase));
            var names = parameter?.Descendants().Where(e => e.Name.LocalName == "Component")
                .Select(c => (string?)c.Attribute("Name")).ToList();
            return names is { Count: 2 } && names[0] == target.Db && names[1] == target.Member;
        });

    // Quita los AWL generados antes: desde su comentario hasta la línea vacía que los cierra.
    private static void RemoveGenerated(XDocument block)
    {
        foreach (var start in block.Descendants().Where(IsStatement)
                     .Where(s => Token(s) == "COMMENT" && CommentOf(s)?.Trim().StartsWith(ExpectedAwl.CommentPrefix.Trim(), StringComparison.Ordinal) == true)
                     .ToList())
        {
            var remove = new List<XElement> { start };
            foreach (var next in start.ElementsAfterSelf().Where(IsStatement))
            {
                remove.Add(next);
                if (Token(next) == "EMPTY_LINE")
                {
                    break;
                }
            }
            foreach (var statement in remove)
            {
                statement.Remove();
            }
        }
    }

    // ------------------------------------------------------------------ Escribir

    private static void Insert(XElement call, LayoutComponent component, IReadOnlyList<IReadOnlyList<AwlLine>> groups)
    {
        var ns = call.Name.Namespace;
        var unit = call.Ancestors().FirstOrDefault(a => a.Name.LocalName == "SW.Blocks.CompileUnit") ?? call.Parent!;
        var uid = unit.Descendants().Select(e => (string?)e.Attribute("UId"))
            .Select(v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();

        // Todo se construye antes de tocar el FB: si un operando no se puede escribir, el FB se queda como estaba.
        var statements = new List<XElement> { Comment(ns, ++uid, " " + ExpectedAwl.Comment(component)) };
        foreach (var line in groups.SelectMany(g => g))
        {
            statements.Add(Statement(ns, ++uid, line));
        }
        statements.Add(new XElement(ns + "StlStatement", new XAttribute("UId", ++uid), new XElement(ns + "StlToken", new XAttribute("Text", "EMPTY_LINE"))));

        // Delante de los comentarios que encabezan la llamada («--- VALVULA A ---»).
        var before = call;
        while (before.ElementsBeforeSelf().LastOrDefault(IsStatement) is { } previous && Token(previous) == "COMMENT")
        {
            before = previous;
        }
        before.AddBeforeSelf(statements);
    }

    private static XElement Comment(XNamespace ns, int uid, string text) =>
        new(ns + "StlStatement", new XAttribute("UId", uid),
            new XElement(ns + "LineComment", new XAttribute("Inserted", "false"), new XElement(ns + "Text", text)),
            new XElement(ns + "StlToken", new XAttribute("Text", "COMMENT")));

    private static XElement Statement(XNamespace ns, int uid, AwlLine line)
    {
        var statement = new XElement(ns + "StlStatement", new XAttribute("UId", uid));
        if (line.Label != null)
        {
            statement.Add(new XElement(ns + "LabelDeclaration", new XElement(ns + "Label", new XAttribute("Name", line.Label))));
        }
        statement.Add(new XElement(ns + "StlToken", new XAttribute("Text", line.Operation)));
        switch (line.Kind)
        {
            case AwlOperand.Label:
                statement.Add(new XElement(ns + "Access", new XAttribute("Scope", "Label"), new XElement(ns + "Label", new XAttribute("Name", line.Operand))));
                break;
            case AwlOperand.Char:
                // Como exporta TIA un «L 'A'» en AWL.
                statement.Add(new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                    new XElement(ns + "Constant", new XElement(ns + "ConstantType", "String"), new XElement(ns + "ConstantValue", line.Operand))));
                break;
            case AwlOperand.Signal:
                statement.Add(Variable(ns, line.Operand));
                break;
            case AwlOperand.Step:
                var target = Parse(line.Operand[..line.Operand.LastIndexOf(".step[", StringComparison.Ordinal)]);
                var symbol = new XElement(ns + "Symbol", target.Components.Select(c => new XElement(ns + "Component", new XAttribute("Name", c))));
                symbol.Add(new XElement(ns + "Component", new XAttribute("Name", "step"), new XAttribute("AccessModifier", "Array"),
                    new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                        new XElement(ns + "Constant", new XElement(ns + "ConstantType", "DInt"),
                            new XElement(ns + "ConstantValue", line.Step.ToString(CultureInfo.InvariantCulture))))));
                statement.Add(new XElement(ns + "Access", new XAttribute("Scope", "GlobalVariable"), symbol));
                break;
        }
        return statement;
    }

    private static XElement Variable(XNamespace ns, string text)
    {
        var (local, components) = Parse(text);
        return new XElement(ns + "Access", new XAttribute("Scope", local ? "LocalVariable" : "GlobalVariable"),
            new XElement(ns + "Symbol", components.Select(c => new XElement(ns + "Component", new XAttribute("Name", c)))));
    }

    // «"DB"."miembro"» → global (DB, miembro); «#stat.x» → local (stat, x). Direcciones absolutas e índices no.
    internal static (bool Local, List<string> Components) Parse(string text)
    {
        var local = text.StartsWith('#');
        var rest = local ? text[1..] : text;
        var components = new List<string>();
        var i = 0;
        while (i < rest.Length)
        {
            string part;
            if (rest[i] == '"')
            {
                var end = rest.IndexOf('"', i + 1);
                if (end < 0)
                {
                    break;
                }
                part = rest[(i + 1)..end];
                i = end + 1;
            }
            else
            {
                var end = rest.IndexOf('.', i);
                part = end < 0 ? rest[i..] : rest[i..end];
                i = end < 0 ? rest.Length : end;
                if (part.Length == 0 || part.StartsWith('%') || part.Contains('[') || part.Contains(' '))
                {
                    throw new NotSupportedException(text);
                }
            }
            components.Add(part);
            if (i < rest.Length)
            {
                if (rest[i] != '.')
                {
                    throw new NotSupportedException(text);
                }
                i++;
            }
        }
        if (components.Count == 0)
        {
            throw new NotSupportedException(text);
        }
        return (local, components);
    }
}
