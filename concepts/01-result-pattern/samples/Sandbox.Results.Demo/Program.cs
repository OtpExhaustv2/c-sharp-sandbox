using Sandbox.Results.Demo;

// Usage: dotnet run --project concepts/01-result-pattern/samples/Sandbox.Results.Demo -- [basics|collections|advanced|extensions|third-party]
var demo = args.FirstOrDefault() ?? "basics";

switch (demo)
{
    case "basics": await ResultExamples.Run(args); break;
    case "collections": await CollectionExamples.Run(); break;
    case "advanced": await AdvancedCollectionExamples.Run(); break;
    case "extensions": await ExtensionsExamples.Run(); break;
    case "third-party": await ThirdPartyWrappingExamples.Run(); break;
    default:
        Console.WriteLine($"Unknown demo '{demo}'. Choose: basics, collections, advanced, extensions, third-party.");
        break;
}
