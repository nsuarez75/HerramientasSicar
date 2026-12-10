#nullable enable
using Xunit;
using System;
using System.Collections.Generic;
using System.Linq;
// Estado esperado de DiagExpected con señales inventadas: una mesa con dos detectores de pieza y una válvula de dos
// cilindros, como las llamadas a FB421 / FB422 de un FB de layout.
using HerramientasSICAR.Core.Expected;
using HerramientasSICAR.Core.Lad;
using HerramientasSICAR.Core.Sicar;
using static HerramientasSICAR.Core.Lad.LadExpression;

namespace HerramientasSICAR.Tests;

public class ExpectedStateTests
{
    private const string Db = "DiagExpectedStateSeq007_DB";

    private static Operand G(string name) => new(OperandScope.Global, [name], "\"" + name + "\"");

    private static ContactExpression C(string name, bool negated = false) => new(G(name), negated);

    private static string Q(string name) => "\"" + name + "\"";

    private static readonly LayoutComponent PP01 = new(ComponentKind.PartPresent, new ExpectedTarget(Db, "Mesa-PP01")) { Sensor = Q("Mesa-PP01") };
    private static readonly LayoutComponent PP02 = new(ComponentKind.PartPresent, new ExpectedTarget(Db, "Mesa-PP02")) { Sensor = Q("Mesa-PP02") };

    private static readonly LayoutComponent YA = new(ComponentKind.Valve, new ExpectedTarget(Db, "Mesa-YA"))
    {
        HomeSensors = [Q("Mesa-YAZ1H"), Q("Mesa-YAZ2H")],
        WorkSensors = [Q("Mesa-YAZ1W"), Q("Mesa-YAZ2W")],
        Cylinders = [(Q("Mesa-YAZ1H"), Q("Mesa-YAZ1W")), (Q("Mesa-YAZ2H"), Q("Mesa-YAZ2W"))],
    };

    // Marcas sumario de la mesa, como las de un FB Summary.
    private static readonly Dictionary<string, LadExpression> Summary = new()
    {
        [Q("Mesa-PresenciaOK")] = Series(C("Mesa-PP01"), C("Mesa-PP02")),
        [Q("Mesa-AusenciaOK")] = Series(C("Mesa-PP01", true), C("Mesa-PP02", true)),
        [Q("Mesa-YA-H")] = Series(C("Mesa-YAZ1H"), C("Mesa-YAZ2H")),
        [Q("Mesa-YA-W")] = Series(C("Mesa-YAZ1W"), C("Mesa-YAZ2W")),
        [Q("Mesa-Cerrada")] = C("Mesa-YA-W"),
        [Q("Mesa-Degradado")] = Parallel(C("Mesa-SoloA"), C("Mesa-SoloB")),
    };

    private static SignalModel Model() => new(Summary, [PP01, PP02, YA]);

    private static SequenceStep Step(int number, LadExpression? ilock, LadExpression? trans = null, bool manual = false)
    {
        var sections = new Dictionary<SectionKind, LadExpression>();
        if (ilock != null)
        {
            sections[SectionKind.IlockAuto] = ilock;
        }
        if (trans != null)
        {
            sections[SectionKind.TransAuto] = trans;
        }
        if (manual)
        {
            sections[SectionKind.LimitManual] = Rail;
        }
        return new SequenceStep(number, SicarNumbering.StepLabel(number), number) { Sections = sections };
    }

    private static ExpectedCell Calc(LayoutComponent component, LadExpression? ilock, LadExpression? trans = null) =>
        ExpectedStateCalculator.Calculate(component, Step(5, ilock, trans), Model());

    [Fact]
    public void Calculate_SensorInIlock_ReadsStateAndInTransReadsEdge()
    {
        Assert.Equal(new ExpectedCell('1', ExpectedOrigin.Logic), Calc(PP01, C("Mesa-PP01")));
        Assert.Equal(new ExpectedCell('0', ExpectedOrigin.Logic), Calc(PP01, C("Mesa-PP01", true)));
        Assert.Equal(new ExpectedCell('+', ExpectedOrigin.Logic), Calc(PP01, null, C("Mesa-PP01")));
        Assert.Equal(new ExpectedCell('-', ExpectedOrigin.Logic), Calc(PP01, null, C("Mesa-PP01", true)));
    }

    [Fact]
    public void Calculate_SensorInIlockAndTrans_TransWins()
    {
        Assert.Equal('+', Calc(PP01, C("Mesa-PP01", true), C("Mesa-PP01")).Value);
    }

    [Fact]
    public void Calculate_SummaryMarker_ReachesSensors()
    {
        Assert.Equal('1', Calc(PP02, C("Mesa-PresenciaOK")).Value);
        Assert.Equal('-', Calc(PP02, null, C("Mesa-AusenciaOK")).Value);
    }

    [Fact]
    public void Calculate_NegatedSummaryMarker_SaysNothingAboutEachSensor()
    {
        // «No están todas las piezas» no dice cuál falta.
        Assert.Equal(ExpectedCell.Empty, Calc(PP01, C("Mesa-PresenciaOK", true)));
    }

    [Fact]
    public void Calculate_SensorInSomeBranches_IsBranch()
    {
        // Carga NOK: la ausencia solo se exige en la rama normal.
        var ilock = Parallel(Series(C("Mesa-AusenciaOK"), C("Mesa-LoadNOK", true)), C("Mesa-LoadNOK"));
        Assert.Equal(new ExpectedCell('0', ExpectedOrigin.Branch), Calc(PP01, ilock));
    }

    [Fact]
    public void Calculate_Valve_NeedsAllCylinders()
    {
        Assert.Equal(new ExpectedCell('h', ExpectedOrigin.Logic), Calc(YA, C("Mesa-YA-H")));
        Assert.Equal(ExpectedOrigin.Partial, Calc(YA, C("Mesa-YAZ1H")).Origin);
    }

    [Fact]
    public void Calculate_MovingValve_ExpectsTransitionNotNegatedIlock()
    {
        // El actuador que se mueve en el paso lleva su destino negado en ilockAuto y el destino en transAuto.
        Assert.Equal(new ExpectedCell('W', ExpectedOrigin.Logic), Calc(YA, C("Mesa-YA-W", true), C("Mesa-YA-W")));
    }

    [Fact]
    public void Calculate_AlreadyThereInIlock_IsStateNotTransition()
    {
        // Ilock exige la válvula en trabajo y una marca del trans vuelve a pedirla por una rama: ya está en trabajo.
        var trans = Parallel(Series(C("Mesa-Cerrada"), C("Mesa-Soldar")), C("Mesa-Soldar", true));
        Assert.Equal(new ExpectedCell('w', ExpectedOrigin.Logic), Calc(YA, C("Mesa-YA-W"), trans));
        // Igual con un detector que ya está leyendo.
        Assert.Equal(new ExpectedCell('1', ExpectedOrigin.Logic), Calc(PP01, C("Mesa-PP01"), C("Mesa-PresenciaOK")));
        // Si el trans pide la otra posición, manda el trans.
        Assert.Equal('H', Calc(YA, C("Mesa-YA-W"), C("Mesa-YA-H")).Value);
    }

    [Fact]
    public void Calculate_MovingValveWithIlockBranches_KeepsTransition()
    {
        // Una rama del ilock lleva el destino negado (se tiene que mover) y otra lo pide: sigue siendo «va a trabajo».
        var ilock = Parallel(C("Mesa-YA-W", true), Series(C("Mesa-YA-W"), C("Mesa-Repetir")));
        Assert.Equal('W', Calc(YA, ilock, C("Mesa-YA-W")).Value);
        // Igual con un sensor de trabajo a 0.
        var bySensor = Parallel(C("Mesa-YAZ1W", true), Series(C("Mesa-YA-W"), C("Mesa-Repetir")));
        Assert.Equal('W', Calc(YA, bySensor, C("Mesa-YA-W")).Value);
    }

    [Fact]
    public void Calculate_SameSensorAsHomeAndWork_DoesNotEmptyTheStep()
    {
        // Llamada mal cableada (Z1H y Z1W al mismo sensor): el resto de componentes del paso se sigue calculando.
        var wrong = new LayoutComponent(ComponentKind.Valve, new ExpectedTarget(Db, "Mesa-YB"))
        {
            HomeSensors = [Q("Mesa-YBZ1H")],
            WorkSensors = [Q("Mesa-YBZ1H")],
            Cylinders = [(Q("Mesa-YBZ1H"), Q("Mesa-YBZ1H"))],
        };
        var model = new SignalModel(Summary, [PP01, PP02, YA, wrong]);
        var step = Step(5, Series(C("Mesa-YBZ1H"), C("Mesa-PP01")));
        Assert.Equal('1', ExpectedStateCalculator.Calculate(PP01, step, model).Value);
    }

    [Fact]
    public void Calculate_ImpossibleBranch_IsDiscarded()
    {
        // Con la válvula en reposo, la rama «Cerrada» (válvula en trabajo) no se da: PP02 se exige siempre.
        var ilock = Series(C("Mesa-YA-H"),
            Parallel(Series(C("Mesa-Cerrada"), C("Mesa-PP01")), Series(C("Mesa-Cerrada", true), C("Mesa-PP01"), C("Mesa-PP02"))));
        Assert.Equal(new ExpectedCell('1', ExpectedOrigin.Logic), Calc(PP02, ilock));
    }

    [Fact]
    public void Calculate_ValueDependsOnMode_IsVariantWithConditions()
    {
        var ilock = Parallel(Series(C("Mesa-Degradado", true), C("Mesa-PP01")), Series(C("Mesa-Degradado"), C("Mesa-PP01", true)));
        var cell = Calc(PP01, ilock);
        Assert.Equal(ExpectedOrigin.Variant, cell.Origin);
        Assert.Equal(' ', cell.Value);
        Assert.Contains(cell.Variants, v => v.Value == '1' && v.Conditions.SequenceEqual(new Dictionary<string, bool> { [Q("Mesa-Degradado")] = false }));
        Assert.Contains(cell.Variants, v => v.Value == '0' && v.Conditions.SequenceEqual(new Dictionary<string, bool> { [Q("Mesa-Degradado")] = true }));
    }

    [Fact]
    public void Calculate_ValueDependsOnAnotherSensor_IsConflict()
    {
        // Lo que se pide a PP01 depende de PP02, que no es una condición de modo.
        var ilock = Parallel(Series(C("Mesa-PP02"), C("Mesa-PP01")), Series(C("Mesa-PP02", true), C("Mesa-PP01", true)));
        Assert.Equal(ExpectedOrigin.Conflict, Calc(PP01, ilock).Origin);
    }

    [Fact]
    public void AutomaticSteps_ManualSteps_AreLeftOut()
    {
        var sequence = new SequenceBlock(7, "Mesa") { Steps = [Step(1, C("A")), Step(200, null, manual: true)] };
        Assert.Equal([1], ExpectedStateCalculator.AutomaticSteps(sequence).Select(s => s.Number));
    }

    [Fact]
    public void Awl_Variant_WritesValuePerMode()
    {
        var ilock = Parallel(Series(C("Mesa-Degradado", true), C("Mesa-PP01")), Series(C("Mesa-Degradado"), C("Mesa-PP01", true)));
        var cell = Calc(PP01, ilock);
        var awl = ExpectedAwl.For(PP01 with { Block = "CallLayoutFixture01_FB", Network = 3 },
            new Dictionary<int, IReadOnlyList<ExpectedVariant>> { [5] = cell.Variants, [10] = cell.Variants });

        Assert.StartsWith("// Generacion dinamica de estados del sensor Mesa-PP01", awl);
        Assert.Single(awl.Split('\n'), l => l.TrimStart().StartsWith("//"));
        Assert.Contains("AN    \"Mesa-Degradado\"", awl);
        Assert.Contains("L     '1'", awl);
        Assert.Contains("L     '0'", awl);
        Assert.Contains("T     \"DiagExpectedStateSeq007_DB\".\"Mesa-PP01\".step[10]", awl);
    }

    [Fact]
    public void Awl_ComponentsOfTheSameBlock_DoNotRepeatLabels()
    {
        var ilock = Parallel(Series(C("Mesa-Degradado", true), C("Mesa-PP01"), C("Mesa-PP02")),
            Series(C("Mesa-Degradado"), C("Mesa-PP01", true), C("Mesa-PP02", true)));
        var labels = new AwlLabels();
        var first = ExpectedAwl.For(PP01, new Dictionary<int, IReadOnlyList<ExpectedVariant>> { [5] = Calc(PP01, ilock).Variants }, labels);
        var second = ExpectedAwl.For(PP02, new Dictionary<int, IReadOnlyList<ExpectedVariant>> { [5] = Calc(PP02, ilock).Variants }, labels);

        static List<string> Declared(string awl) => System.Text.RegularExpressions.Regex
            .Matches(awl, @"^([A-Z]\d{3}):", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        var all = Declared(first).Concat(Declared(second)).ToList();
        Assert.NotEmpty(Declared(second));
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Contains("W002:", second);
    }

    [Fact]
    public void LayoutReader_Calls_GiveComponentsWithSensors()
    {
        static LadValue V(string name) => LadValue.Of(G(name));
        var expected = LadValue.Of(new Operand(OperandScope.Global, [Db, "Mesa-YA"], $"\"{Db}\".\"Mesa-YA\""));
        var valve = new BlockCall("Call", "FB")
        {
            Inputs = new Dictionary<string, LadValue>
            {
                ["z1h"] = V("Mesa-YAZ1H"), ["z1w"] = V("Mesa-YAZ1W"),
                ["z2h"] = LadValue.Of(new Operand(OperandScope.Literal, [], "false")),
                ["expectedstate"] = expected,
            },
        };
        var block = new PlcBlock(BlockKind.FB, 1411, "CallLayoutFixture01_FB", "STL") { Networks = [new Network(2, "STL") { Calls = [valve] }] };

        var component = Assert.Single(LayoutReader.Read([block]));
        Assert.Equal(ComponentKind.Valve, component.Kind);
        Assert.Equal(new ExpectedTarget(Db, "Mesa-YA"), component.Target);
        Assert.Equal(7, component.Sequence);
        Assert.Equal([Q("Mesa-YAZ1H")], component.HomeSensors);
        Assert.Equal(("CallLayoutFixture01_FB", 2), (component.Block, component.Network));
    }

    [Fact]
    public void ComponentNames_FromSignal_RecognizesPartPresentAndValve()
    {
        Assert.Equal(ComponentKind.PartPresent, ComponentNames.FromSignal(Q("Mesa-PP03"), Db)!.Kind);
        var valve = ComponentNames.FromSignal(Q("Mesa-YB-H"), Db)!;
        Assert.Equal("Mesa-YB", valve.Target.Member);
        Assert.Equal([Q("Mesa-YB-W")], valve.WorkSensors);
        Assert.Null(ComponentNames.FromSignal(Q("Mesa-Degradado"), Db));
    }
}
