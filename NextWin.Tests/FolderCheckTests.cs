using NextWin.Core.IO;

namespace NextWin.Tests;

public class FolderCheckTests
{
    [Theory]
    [InlineData(@"D:\Backup\nextwin", FolderProblem.None)]
    [InlineData(@"\\nas\share\nextwin", FolderProblem.None)]
    [InlineData("", FolderProblem.Empty)]
    [InlineData("   ", FolderProblem.Empty)]
    [InlineData(@"nextwin", FolderProblem.NotAbsolute)]
    [InlineData(@"D:\", FolderProblem.DriveRoot)]
    [InlineData(@"D:", FolderProblem.NotAbsolute)]
    [InlineData("D:\a\" & del *", FolderProblem.BadCharacters)]
    [InlineData(@"D:\a|b", FolderProblem.BadCharacters)]
    public void Folder_checks(string folder, FolderProblem expected) => Assert.Equal(expected, FolderCheck.Check(folder));
}
