using IndustrialFrontier.Core;

if (args.Length > 0 && args[0] == "--recovery") return RecoveryWorkbench.Run(args[1..]);
if (args.Contains("--exchange-demo", StringComparer.Ordinal)) return ExchangeWorkbench.Run(demo: true);
if (args.Contains("--exchange", StringComparer.Ordinal)) return ExchangeWorkbench.Run(demo: false);
if (args.Contains("--claims-demo", StringComparer.Ordinal)) return ClaimWorkbench.Run(demo: true);
if (args.Contains("--claims", StringComparer.Ordinal)) return ClaimWorkbench.Run(demo: false);
if (args.Contains("--frontier-demo", StringComparer.Ordinal)) return FrontierWorkbench.Run(demo: true);
if (args.Contains("--frontier", StringComparer.Ordinal)) return FrontierWorkbench.Run(demo: false);

var state = ExchangeState.Fixture();
void Status() => Console.WriteLine(FormattableString.Invariant(
    $"Tick {state.Tick} | Cargo {state.PlayerCargo} | Player {state.PlayerCredits:F2} CR | Stock {state.StationStock} | Station {state.StationCredits:F2} CR | Quote {Exchange.Quote(state):F2} CR/unit"));

if (args.Contains("--demo", StringComparer.Ordinal))
{
    Status();
    var command = Guid.Parse("b52dce13-2a70-4c6a-90c0-4c71d9340300");
    var result = Exchange.Sell(state, command, 10);
    if (!result.Success) return 1;
    state = result.State;
    state = Exchange.Advance(state, 10);
    state = SaveCodec.Decode(SaveCodec.Encode(state));
    var replay = Exchange.Sell(state, command, 10);
    Status();
    return replay.Success && ReferenceEquals(state, replay.State) && state.PlayerCredits == 100m ? 0 : 1;
}

Console.WriteLine("Industrial Frontier headless workbench (simulated cargo only).");
Console.WriteLine("status | sell <units> | advance <ticks> | save <path> | load <path> | quit");
Status();
while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null) break;
    var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (parts.Length == 0) continue;
    if (parts[0] == "quit") break;
    try
    {
        switch (parts[0])
        {
            case "status": Status(); break;
            case "sell" when parts.Length == 2 && long.TryParse(parts[1], out var units):
                var sale = Exchange.Sell(state, Guid.NewGuid(), units);
                if (sale.Success) { state = sale.State; Console.WriteLine($"Received {sale.Receipt!.Total} CR."); }
                else Console.WriteLine(sale.Error);
                break;
            case "advance" when parts.Length == 2 && long.TryParse(parts[1], out var ticks):
                state = Exchange.Advance(state, ticks); Status(); break;
            case "save" when parts.Length == 2:
                var path = Path.GetFullPath(parts[1]);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllText(temp, SaveCodec.Encode(state)); File.Move(temp, path, true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                Console.WriteLine("Saved."); break;
            case "load" when parts.Length == 2:
                state = SaveCodec.Decode(File.ReadAllText(parts[1])); Status(); break;
            default: Console.WriteLine("Unknown command or invalid arguments."); break;
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
        or OverflowException or System.Text.Json.JsonException or InvalidDataException)
    { Console.WriteLine(ex.Message); }
}
return 0;
