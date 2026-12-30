using System.Globalization;

namespace Orderflow.Chaos;

/// <param name="Rate">Orders a second. The emulator starts to throttle at about 7.</param>
/// <param name="Kill">Whether services are killed while the orders come in.</param>
/// <param name="Safeguards">Whether the inbox and the provider's key are on. Without them, the test has to find doubled orders.</param>
/// <param name="Seed">Decides the baskets and the kills, though not which message a kill happens to hit.</param>
/// <param name="SaveTo">A file for the result, as JSON.</param>
public sealed record Options(int Seconds, int Rate, bool Kill, bool Safeguards, int Seed, string? SaveTo)
{
    public const string Usage = """
        Places orders while it kills the services at random, then counts what was lost or doubled.

          --seconds 60     how long orders come in
          --rate 3         orders a second; the emulator slows everything down from about 7
          --seed 1         another number gives other baskets and other kills
          --no-kills       only measure how long an order takes
          --control        switch off the inbox and the provider's key; now it has to find doubled orders
          --save FILE      write the result as JSON
        """;

    public static Options? Parse(string[] args)
    {
        var options = new Options(60, 3, Kill: true, Safeguards: true, 1, null);
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--no-kills":
                    options = options with { Kill = false };
                    break;
                case "--control":
                    options = options with { Safeguards = false };
                    break;
                case "--save" when i + 1 < args.Length:
                    options = options with { SaveTo = args[++i] };
                    break;
                case "--seconds" or "--rate" or "--seed" when i + 1 < args.Length
                    && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0:
                    options = args[i++] switch
                    {
                        "--seconds" => options with { Seconds = number },
                        "--rate" => options with { Rate = number },
                        _ => options with { Seed = number },
                    };
                    break;
                default:
                    return null;
            }
        }

        return options;
    }
}
