#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
// Convenio de nombres SICAR de los actuadores: «…-YA-H» y «…-YA-W» son el reposo y el trabajo del actuador «…-YA», y
// nunca están a 1 a la vez. Lo usan Sincro Checker y DiagExpected para descartar estados físicamente imposibles.
using System.Text.RegularExpressions;

namespace HerramientasSICAR.Core.Sicar;

public static class ActuatorSignals
{
    // Grupo 1: el actuador; grupo 2: H o W.
    // .NET Framework no tiene GeneratedRegex: se crea la primera vez que se usa.
    public static Regex HomeWork() => _HomeWork ??= new Regex(@"^(.*-Y[A-Z0-9]+)-([HW])$", RegexOptions.IgnoreCase);

    private static Regex? _HomeWork;

    // La otra posición del mismo actuador, con el formato del operando («"…-YA-H"» → «"…-YA-W"»); null si no es un -H/-W.
    public static string? Counterpart(string signal)
    {
        var quoted = signal.Length > 1 && signal[0] == '"' && signal[^1] == '"';
        var match = HomeWork().Match(quoted ? signal[1..^1] : signal);
        if (!match.Success)
        {
            return null;
        }
        var other = match.Groups[1].Value + "-" + (match.Groups[2].Value.Equals("H", StringComparison.OrdinalIgnoreCase) ? "W" : "H");
        return quoted ? "\"" + other + "\"" : other;
    }
}
