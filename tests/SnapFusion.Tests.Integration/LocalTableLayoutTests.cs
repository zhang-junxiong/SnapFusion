using System.Windows;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class LocalTableLayoutTests
{
    [Fact]
    public void GridKeepsEmptyCellsAndFlagsTextSpanningAColumn()
    {
        RecognitionItem[] text =
        [
            new("测试项目", new Int32Rect(8, 6, 105, 8)),
            new("BIOS", new Int32Rect(8, 45, 35, 8)),
            new("1.02", new Int32Rect(208, 45, 35, 8))
        ];
        var result = LocalTableLayout.Arrange(300, 65, text, [0, 100, 200, 300], [0, 20, 40, 65]);
        Assert.Equal("BIOS", result.Cells[2, 0]);
        Assert.True(string.IsNullOrEmpty(result.Cells[2, 1]));
        Assert.Equal("1.02", result.Cells[2, 2]);
        Assert.True(result.NeedsReview);
        Assert.Equal(1, result.ColumnAt(100));
        Assert.Equal("BIOS\t\t1.02", LocalTableLayout.ToTsv([["BIOS", "", "1.02"]]));
    }

    [Fact]
    public void RightAlignedNumbersOfDifferentLengthsShareAColumn()
    {
        RecognitionItem[] text =
        [
            new("BIOS", new Int32Rect(4, 4, 30, 10)),
            new("8", new Int32Rect(150, 4, 8, 10)),
            new("EC", new Int32Rect(4, 30, 15, 10)),
            new("12345678", new Int32Rect(95, 30, 63, 10))
        ];
        var result = LocalTableLayout.Arrange(170, 50, text, [], []);
        Assert.Equal(2, result.Cells.GetLength(1));
        Assert.Equal("8", result.Cells[0, 1]);
        Assert.Equal("12345678", result.Cells[1, 1]);
    }

    [Fact]
    public void BorderlessLayoutAlignsSparseRowsWithThePopulatedRow()
    {
        RecognitionItem[] text =
        [
            new("Model", new Int32Rect(4, 4, 28, 11)),
            new("State", new Int32Rect(105, 5, 27, 11)),
            new("Passed", new Int32Rect(107, 29, 32, 11))
        ];
        var result = LocalTableLayout.Arrange(220, 60, text, [], []);
        Assert.Equal(2, result.Cells.GetLength(0));
        Assert.Equal(2, result.Cells.GetLength(1));
        Assert.Null(result.Cells[1, 0]);
        Assert.Equal("Passed", result.Cells[1, 1]);
    }
}
