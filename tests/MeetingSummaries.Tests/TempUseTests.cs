namespace MeetingSummaries.Tests;

/// <summary>Every folder and file a test makes comes from TestTemp (background-tools-lib's tests/Shared/TestTemp.cs),
/// in the run's folder, which goes when the run ends: no test asks the system for its temp folder itself.</summary>
public sealed class TempUseTests
{
    [Fact]
    public void Only_TestTemp_asks_where_the_temp_folder_is() => TestTemp.AssertNoDirectTempUse(TestTemp.ProjectFolder);
}
