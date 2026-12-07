namespace Dsh.WorkingDirectory.Tests;

public sealed class DirectoryPickerErrorTests
{
    [Fact]
    public void T465CarriesTheBusinessCodeAndSubjectPath()
    {
        var error = new DirectoryPickerError(
            DirectoryPickerErrorCode.DirectoryExists, "/work/child", "already there");

        Assert.Equal(DirectoryPickerErrorCode.DirectoryExists, error.Code);
        Assert.Equal("/work/child", error.Path);
        Assert.Equal("already there", error.Message);
    }

    [Fact]
    public void T466HasAStableErrorName()
    {
        Assert.Equal("DirectoryPickerError", DirectoryPickerError.ErrorName);
    }

    [Fact]
    public void T467KeepsTheClosedCodeVocabulary()
    {
        Assert.Equal(3, Enum.GetValues<DirectoryPickerErrorCode>().Length);
        Assert.Equal(DirectoryPickerErrorCode.DirectoryUnreadable, (DirectoryPickerErrorCode)0);
        Assert.Equal(DirectoryPickerErrorCode.DirectoryExists, (DirectoryPickerErrorCode)1);
        Assert.Equal(DirectoryPickerErrorCode.DirectoryCreateFailed, (DirectoryPickerErrorCode)2);
    }

    [Fact]
    public void T468RejectsAMissingSubjectPath()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new DirectoryPickerError(DirectoryPickerErrorCode.DirectoryUnreadable, null!, "bad path"));
    }
}
