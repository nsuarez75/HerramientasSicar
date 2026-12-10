#nullable enable
using Xunit;
using System.Collections.Generic;
using System.Linq;
// El AWL de las casillas variantes metido en un FB de layout inventado, con la forma de los que exporta TIA V19: una red
// AWL con un comentario, una etiqueta propia y la llamada del detector.
using System.Xml.Linq;
using HerramientasSICAR.Core.Expected;

namespace HerramientasSICAR.Tests;

public class LayoutAwlWriterTests
{
    private const string Db = "DiagExpectedStateSeq007_DB";
    private const string Ns = "http://www.siemens.com/automation/Openness/SW/NetworkSource/StatementList/v5";

    private static readonly LayoutComponent PP01 =
        new(ComponentKind.PartPresent, new ExpectedTarget(Db, "Mesa-PP01")) { Sensor = "\"Mesa-PP01\"", Block = "CallLayoutFixture01_FB" };

    private static XDocument Block() => XDocument.Parse($$"""
        <?xml version="1.0" encoding="utf-8"?>
        <Document>
          <SW.Blocks.FB ID="0">
            <AttributeList><Name>CallLayoutFixture01_FB</Name></AttributeList>
            <ObjectList>
              <SW.Blocks.CompileUnit ID="5" CompositionName="CompileUnits">
                <AttributeList>
                  <NetworkSource><StatementList xmlns="{{Ns}}">
                    <StlStatement UId="21"><LabelDeclaration><Label Name="M001" /></LabelDeclaration><StlToken Text="NOP_0" /></StlStatement>
                    <StlStatement UId="22"><StlToken Text="EMPTY_LINE" /></StlStatement>
                    <StlStatement UId="23"><LineComment Inserted="false"><Text> --- SENSOR 1 ---</Text></LineComment><StlToken Text="COMMENT" /></StlStatement>
                    <StlStatement UId="24">
                      <StlToken Text="CALL" />
                      <Access Scope="Call">
                        <CallInfo BlockType="FB">
                          <Instance Scope="LocalVariable"><Component Name="Mesa-PP01" /></Instance>
                          <Parameter Name="expectedState" Section="Input">
                            <Access Scope="GlobalVariable"><Symbol><Component Name="{{Db}}" /><Component Name="Mesa-PP01" /></Symbol></Access>
                          </Parameter>
                        </CallInfo>
                      </Access>
                    </StlStatement>
                  </StatementList></NetworkSource>
                  <ProgrammingLanguage>STL</ProgrammingLanguage>
                </AttributeList>
              </SW.Blocks.CompileUnit>
            </ObjectList>
          </SW.Blocks.FB>
        </Document>
        """);

    private static LayoutAwl Awl() => new(PP01, new Dictionary<int, IReadOnlyList<ExpectedVariant>>
    {
        [5] =
        [
            new ExpectedVariant(new Dictionary<string, bool> { ["\"Mesa-Degradado\""] = false }, '1'),
            new ExpectedVariant(new Dictionary<string, bool> { ["\"Mesa-Degradado\""] = true }, '0'),
        ],
    });

    private static List<XElement> Statements(XDocument block) => block.Descendants(XName.Get("StlStatement", Ns)).ToList();

    private static string Token(XElement statement) => (string)statement.Element(XName.Get("StlToken", Ns))!.Attribute("Text")!;

    [Fact]
    public void Apply_InsertsBeforeTheCallAndItsComment()
    {
        var problems = new List<string>();
        var result = LayoutAwlWriter.Apply(Block(), [Awl()], problems);

        Assert.Empty(problems);
        var tokens = Statements(result).Select(Token).ToList();
        var generated = tokens.IndexOf("COMMENT");
        Assert.Equal("NOP_0", tokens[0]);
        Assert.Contains(ExpectedAwl.CommentPrefix + "Mesa-PP01", Statements(result)[generated].Value);
        // El AWL acaba en una línea vacía y luego vienen el comentario de la llamada y la llamada.
        Assert.Equal(["EMPTY_LINE", "COMMENT", "CALL"], tokens.TakeLast(3));
        // No repite la etiqueta M001 que ya tenía el FB.
        var labels = result.Descendants(XName.Get("LabelDeclaration", Ns)).Select(d => (string)d.Element(XName.Get("Label", Ns))!.Attribute("Name")!).ToList();
        Assert.Equal(labels.Count, labels.Distinct().Count());
        // UId sin repetir en la red.
        var uids = Statements(result).Select(s => (string)s.Attribute("UId")!).ToList();
        Assert.Equal(uids.Count, uids.Distinct().Count());
        // El paso va al elemento del array step del miembro.
        Assert.Contains(result.Descendants(XName.Get("Component", Ns)), c => (string?)c.Attribute("Name") == "step" && (string?)c.Attribute("AccessModifier") == "Array");
    }

    [Fact]
    public void Apply_AgainReplacesAndWithoutVariantsRemoves()
    {
        var problems = new List<string>();
        var once = LayoutAwlWriter.Apply(Block(), [Awl()], problems);
        var twice = LayoutAwlWriter.Apply(once, [Awl()], problems);
        Assert.Equal(LayoutAwlWriter.ToXml(once), LayoutAwlWriter.ToXml(twice));

        var removed = LayoutAwlWriter.Apply(once, [], problems);
        Assert.True(XNode.DeepEquals(Block().Root, removed.Root));
        Assert.True(LayoutAwlWriter.HasGenerated(once));
        Assert.False(LayoutAwlWriter.HasGenerated(removed));
    }

    [Fact]
    public void Apply_UnsupportedOperand_LeavesTheBlockAsItWas()
    {
        var awl = new LayoutAwl(PP01, new Dictionary<int, IReadOnlyList<ExpectedVariant>>
        {
            [5] =
            [
                new ExpectedVariant(new Dictionary<string, bool> { ["%M10.0"] = false }, '1'),
                new ExpectedVariant(new Dictionary<string, bool> { ["%M10.0"] = true }, '0'),
            ],
        });
        var problems = new List<string>();
        var result = LayoutAwlWriter.Apply(Block(), [awl], problems);
        Assert.Single(problems);
        Assert.True(XNode.DeepEquals(Block().Root, result.Root));
    }

    [Fact]
    public void Parse_GlobalAndLocalPaths()
    {
        var (local, components) = LayoutAwlWriter.Parse("\"DB\".\"a b\".c");
        Assert.False(local);
        Assert.Equal(["DB", "a b", "c"], components);
        (local, components) = LayoutAwlWriter.Parse("#stat.x");
        Assert.True(local);
        Assert.Equal(["stat", "x"], components);
    }
}
