using ShopAssist.Evals;

var mode = args.FirstOrDefault() ?? "";
if (mode is not ("offline" or "live" or "all"))
{
    Console.WriteLine("usage: dotnet run --project src/ShopAssist.Evals -- offline | live | all");
    return 2;
}

var results = new List<CheckResult>();
if (mode is "offline" or "all") results.AddRange(await OfflineChecks.RunAsync());
if (mode is "live" or "all") results.AddRange(await LiveEval.RunAsync());

foreach (var r in results)
{
    Console.ForegroundColor = r.Passed ? ConsoleColor.Green : ConsoleColor.Red;
    Console.Write(r.Passed ? "PASS  " : "FAIL  ");
    Console.ResetColor();
    Console.WriteLine(r.Name + (r.Detail is null ? "" : $"  -- {r.Detail}"));
}

var passed = results.Count(r => r.Passed);
Console.WriteLine($"\n{passed}/{results.Count} passed");

// The exit code is what CI reads on Day 16.
return passed == results.Count ? 0 : 1;
