using VHWuWa.Core.Services;
using Xunit;

namespace VHWuWa.Core.Tests;

public class ReleaseNotesFormatterTests
{
    [Fact]
    public void GithubNotesBecomeReadableWithoutLosingIdentifiers()
    {
        var input = "# Bản cập nhật\r\n\r\n### Đã sửa\r\n- **8.897** dòng\r\n- "+ (char)96 +"Player_Name"+ (char)96 +"\r\n[Hỗ trợ](https://example.org)";
        Assert.Equal("Bản cập nhật\n\nĐã sửa\n• 8.897 dòng\n• Player_Name\nHỗ trợ (https://example.org)",
            ReleaseNotesFormatter.PlainText(input));
    }

    [Fact]
    public void PlainTextAndTechnicalPathsRemainUnchanged()
    {
        const string input = @"D:\Game\Wuthering Waves\Client\Content\PAK_99_P.pak";
        Assert.Equal(input, ReleaseNotesFormatter.PlainText(input));
        Assert.Equal("", ReleaseNotesFormatter.PlainText(null));
    }

    [Fact]
    public void SummaryIsBoundedAndKeepsWholeWords()
    {
        Assert.Equal("Đã sửa nhiều lỗi…", ReleaseNotesFormatter.Summary("Đã sửa nhiều lỗi trong bản dịch", 20));
    }
}
