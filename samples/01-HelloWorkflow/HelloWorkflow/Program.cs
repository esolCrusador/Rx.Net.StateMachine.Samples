using HelloWorkflow;

var name = args.Length > 0 ? args[0] : "World";

var result = await GreetingRunner.RunAsync(name, Console.Out);

Console.WriteLine();
Console.WriteLine($"Phase 1 (start, wait for Continue):  {result.FirstStatus}");
Console.WriteLine($"Serialized state string:            {result.StateString}");
Console.WriteLine($"Phase 2 (resume from string):       {result.FinalStatus}");
Console.WriteLine($"Final result:                       {result.FinalResult}");
