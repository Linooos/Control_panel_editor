namespace HubV4Tests;

internal static class Program
{
    private static int Main()
    {
        try
        {
            DeploymentTests.Run();
            RuntimeLifecycleTests.Run();
            PatchTests.Run();
            EventTests.Run();
            SnapshotCatalogTests.Run();
            ConcurrencyTests.Run();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("UNEXPECTED TEST HARNESS EXCEPTION: " + ex);
            T.Failures++;
        }
        Console.WriteLine($"{(T.Failures == 0 ? "PASS" : "FAIL")}: {T.Checks} checks, {T.Failures} failure(s)");
        return T.Failures == 0 ? 0 : 1;
    }
}
