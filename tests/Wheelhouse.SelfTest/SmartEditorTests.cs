namespace Wheelhouse.SelfTest;

/// <summary>The smart playlist editor's checks by themselves: <c>-- --only SmartEditor</c>.</summary>
public static class SmartEditorTests
{
    public static async Task RunAsync(Check t)
    {
        var work = Directory.CreateTempSubdirectory("wheelhouse-smart-").FullName;
        try { await ViewModelTests.SmartEditorTestsAsync(t, work); }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }
}
