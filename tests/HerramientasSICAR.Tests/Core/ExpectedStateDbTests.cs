#nullable enable
using Xunit;
using System.Collections.Generic;
using System.Linq;
// DB de estado esperado inventado, con la forma en que lo exporta TIA: un miembro con valores y otro sin ellos.
using System.Xml.Linq;
using HerramientasSICAR.Core.Expected;

namespace HerramientasSICAR.Tests;

public class ExpectedStateDbTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Document>
          <SW.Blocks.GlobalDB ID="0">
            <AttributeList>
              <Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5">
          <Section Name="Static">
            <Member Name="Mesa-YA" Datatype="&quot;typeDiagExpectedState&quot;">
              <AttributeList>
                <BooleanAttribute Name="SetPoint" SystemDefined="true">true</BooleanAttribute>
              </AttributeList>
            </Member>
            <Member Name="Mesa-PP01" Datatype="&quot;typeDiagExpectedState&quot;">
              <AttributeList>
                <BooleanAttribute Name="SetPoint" SystemDefined="true">true</BooleanAttribute>
              </AttributeList>
              <Sections>
                <Section Name="None">
                  <Member Name="step" Datatype="Array[1..12] of Char">
                    <Subelement Path="1"><StartValue>'+'</StartValue></Subelement>
                    <Subelement Path="2"><StartValue>' '</StartValue></Subelement>
                    <Subelement Path="5"><StartValue>'1'</StartValue></Subelement>
                  </Member>
                </Section>
              </Sections>
            </Member>
          </Section>
        </Sections></Interface>
              <Name>DiagExpectedStateSeq007_DB</Name>
              <Number>1707</Number>
            </AttributeList>
          </SW.Blocks.GlobalDB>
        </Document>
        """;

    private static ExpectedStateDb Load() => ExpectedStateDb.Load(XDocument.Parse(Xml));

    [Fact]
    public void Load_ExportedDb_ReadsNameMembersAndValues()
    {
        var db = Load();
        Assert.Equal(("DiagExpectedStateSeq007_DB", 1707, 7, 12), (db.Name, db.Number, db.Sequence, db.Length));
        Assert.Equal(["Mesa-YA", "Mesa-PP01"], db.Members);
        // Los espacios son «sin vigilar» y no cuentan como valor.
        Assert.Equal(new Dictionary<int, char> { [1] = '+', [5] = '1' }, db.Values("Mesa-PP01"));
        Assert.Empty(db.Values("Mesa-YA"));
    }

    [Fact]
    public void SetValues_WritesEveryPositionAndKeepsTheRest()
    {
        var db = Load();
        db.SetValues("Mesa-YA", new Dictionary<int, char> { [1] = 'h', [5] = 'W' });

        var again = ExpectedStateDb.Load(XDocument.Parse(db.ToXml()));
        Assert.Equal(new Dictionary<int, char> { [1] = 'h', [5] = 'W' }, again.Values("Mesa-YA"));
        Assert.Equal(new Dictionary<int, char> { [1] = '+', [5] = '1' }, again.Values("Mesa-PP01"));
        Assert.Equal(12, XDocument.Parse(db.ToXml()).Descendants().Count(e => e.Name.LocalName == "Subelement"
            && e.Parent!.Parent!.Parent!.Parent!.Attribute("Name")!.Value == "Mesa-YA"));
    }

    [Fact]
    public void AddAndRemoveMember_ChangeTheStructure()
    {
        var db = Load();
        db.AddMember("Mesa-PP02");
        db.RemoveMember("Mesa-YA");
        db.SetValues("Mesa-PP02", new Dictionary<int, char> { [3] = '0' });

        var again = ExpectedStateDb.Load(XDocument.Parse(db.ToXml()));
        Assert.Equal(["Mesa-PP01", "Mesa-PP02"], again.Members);
        Assert.Equal(new Dictionary<int, char> { [3] = '0' }, again.Values("Mesa-PP02"));
        // El miembro nuevo lleva el mismo tipo y atributos que los demás, en el espacio de nombres de la interfaz.
        Assert.DoesNotContain("xmlns=\"\"", db.ToXml());
        Assert.Contains("Name=\"Mesa-PP02\" Datatype=\"&quot;typeDiagExpectedState&quot;\"", db.ToXml());
    }
}
