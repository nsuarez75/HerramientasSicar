#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
// DB de estado esperado de una secuencia (DiagExpectedStateSeqNNN_DB) tal como lo exporta TIA: un miembro del tipo
// typeDiagExpectedState por componente, con un carácter por paso en «step». Se cambian los valores de arranque y, si el
// usuario lo pide, se añaden o quitan miembros; el resto del XML (nombre, número, comentarios, orden) queda como estaba.
using System.Xml.Linq;
using HerramientasSICAR.Core.Sicar;
using HerramientasSICAR.Core.SimaticMl;

namespace HerramientasSICAR.Core.Expected;

public sealed class ExpectedStateDb
{
    private const string StepMember = "step";
    private const string DefaultType = "\"typeDiagExpectedState\"";

    private readonly XDocument _document;
    private readonly XElement _static;

    private ExpectedStateDb(XDocument document, XElement block, XElement staticSection)
    {
        _document = document;
        _static = staticSection;
        Name = block.Attribute("Name", true) ?? "";
        Number = int.TryParse(block.Attribute("Number", true), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
        Length = staticSection.Descendants()
            .Where(e => e.Name.LocalName == "Member" && (string?)e.Attribute("Name") == StepMember)
            .Select(e => ArrayLength((string?)e.Attribute("Datatype")))
            .FirstOrDefault(l => l > 0);
        if (Length == 0)
        {
            Length = SicarNumbering.LastStep;
        }
    }

    public string Name { get; }

    public int Number { get; }

    // Caracteres de «step» (uno por paso posible: 228 en SICAR@GST V4).
    public int Length { get; }

    public int? Sequence => ExpectedStateNames.SequenceOf(Name);

    // Miembros en el orden del DB.
    public IReadOnlyList<string> Members => MemberElements().Select(m => (string)m.Attribute("Name")!).ToList();

    public bool HasMember(string member) => FindMember(member) != null;

    // Valores de arranque de un miembro (paso → carácter), sin los vacíos. Un miembro que no existe no tiene valores.
    public IReadOnlyDictionary<int, char> Values(string member)
    {
        var values = new Dictionary<int, char>();
        var step = FindMember(member) is { } element ? StepArray(element) : null;
        if (step == null)
        {
            return values;
        }
        foreach (var sub in step.Elements().Where(e => e.Name.LocalName == "Subelement"))
        {
            if (int.TryParse((string?)sub.Attribute("Path"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var path)
                && ParseChar(sub.Child("StartValue")?.Value) is { } value && value != ExpectedChars.Empty)
            {
                values[path] = value;
            }
        }
        return values;
    }

    // Escribe los valores de un miembro: todas las posiciones, las que no están con un espacio (sin vigilar).
    public void SetValues(string member, IReadOnlyDictionary<int, char> values)
    {
        var element = FindMember(member) ?? throw new ArgumentException($"El DB {Name} no tiene el miembro {member}.", nameof(member));
        var ns = element.Name.Namespace;
        element.Elements().Where(e => e.Name.LocalName == "Sections").Remove();
        var step = new XElement(ns + "Member", new XAttribute("Name", StepMember),
            new XAttribute("Datatype", $"Array[1..{Length}] of Char"));
        for (var i = 1; i <= Length; i++)
        {
            var value = values.TryGetValue(i, out var c) ? c : ExpectedChars.Empty;
            step.Add(new XElement(ns + "Subelement", new XAttribute("Path", i.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "StartValue", Quote(value))));
        }
        // Sections va después de AttributeList y antes del comentario, como lo deja TIA.
        var sections = new XElement(ns + "Sections", new XElement(ns + "Section", new XAttribute("Name", "None"), step));
        var attributes = element.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
        if (attributes != null)
        {
            attributes.AddAfterSelf(sections);
        }
        else
        {
            element.AddFirst(sections);
        }
    }

    // Añade un miembro al final, con los mismos atributos que los demás, sin valores.
    public void AddMember(string member)
    {
        if (HasMember(member))
        {
            return;
        }
        var ns = _static.Name.Namespace;
        var model = MemberElements().FirstOrDefault();
        var element = new XElement(ns + "Member", new XAttribute("Name", member),
            new XAttribute("Datatype", (string?)model?.Attribute("Datatype") ?? DefaultType));
        if (model?.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList") is { } attributes)
        {
            element.Add(new XElement(attributes));
        }
        _static.Add(element);
    }

    public void RemoveMember(string member) => FindMember(member)?.Remove();

    // Otro DB igual sobre el que hacer cambios sin tocar este (el leído del proyecto).
    public ExpectedStateDb Copy() => Load(_document);

    public string ToXml() => _document.Declaration + Environment.NewLine + _document.ToString();

    public void Save(string path) => File.WriteAllText(path, ToXml(), new System.Text.UTF8Encoding(true));

    public static ExpectedStateDb Load(string path) => Load(XDocument.Load(path));

    // Los DB de estado esperado de una carpeta exportada (y sus subcarpetas). TIA nombra cada archivo como el bloque, así
    // que solo se abren los que lo llevan en el nombre.
    public static IReadOnlyList<ExpectedStateDb> LoadAll(string folder) =>
        Directory.EnumerateFiles(folder, "*.xml", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains("DiagExpectedStateSeq", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(f => XDocument.Load(f))
            .Where(d => NameOf(d) is { } name && ExpectedStateNames.IsExpectedStateDb(name))
            .Select(Load)
            .ToList();

    // Lanza InvalidDataException si el XML no es un DB global con sección Static.
    // Se trabaja sobre una copia: el documento que se pasa no cambia.
    public static ExpectedStateDb Load(XDocument document)
    {
        var copy = new XDocument(document);
        var block = copy.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "SW.Blocks.GlobalDB")
            ?? throw new InvalidDataException("El XML no es un DB global.");
        var section = block.Descendants().FirstOrDefault(e => e.Name.LocalName == "Section" && (string?)e.Attribute("Name") == "Static")
            ?? throw new InvalidDataException("El DB no tiene sección Static.");
        return new ExpectedStateDb(copy, block, section);
    }

    // Nombre del DB de un XML sin leerlo entero como DB (null si no es un DB global).
    public static string? NameOf(XDocument document) =>
        document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "SW.Blocks.GlobalDB")?.Attribute("Name", true);

    private IEnumerable<XElement> MemberElements() => _static.Elements().Where(e => e.Name.LocalName == "Member");

    private XElement? FindMember(string member) => MemberElements().FirstOrDefault(m => (string?)m.Attribute("Name") == member);

    private static XElement? StepArray(XElement member) =>
        member.Descendants().FirstOrDefault(e => e.Name.LocalName == "Member" && (string?)e.Attribute("Name") == StepMember);

    // Array[1..228] of Char → 228.
    private static int ArrayLength(string? datatype)
    {
        if (datatype == null)
        {
            return 0;
        }
        var start = datatype.IndexOf("..", StringComparison.Ordinal);
        var end = datatype.IndexOf(']', StringComparison.Ordinal);
        return start > 0 && end > start
            && int.TryParse(datatype.Substring(start + 2, end - start - 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length)
            ? length
            : 0;
    }

    // 'h' → h. TIA escribe los caracteres entre comillas simples.
    private static char? ParseChar(string? text) =>
        text is { Length: 3 } && text[0] == '\'' && text[2] == '\'' ? text[1] : null;

    private static string Quote(char value) => "'" + value + "'";
}
