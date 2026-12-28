using HubLegacyTests;

try
{
    CatalogTests.Run();
    ModelTests.Run();
    StateTests.Run();
    EventTests.Run();
    HttpTests.Run();
    BridgeTests.Run();
}
catch (Exception ex)
{
    Console.WriteLine("FAIL: unhandled test exception: " + ex);
    Environment.Exit(1);
}

Environment.Exit(Check.Summary());
