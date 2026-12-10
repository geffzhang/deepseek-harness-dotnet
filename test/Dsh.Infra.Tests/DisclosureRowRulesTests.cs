namespace Dsh.Infra.Tests;

public class DisclosureRowRulesTests
{
    [Fact]
    public void T945RowActivationNeedsBothFlagsAndPreviewDefaultsToExpandable()
    {
        Assert.True(DisclosureRowRules.DefaultPreviewChevron(true));
        Assert.False(DisclosureRowRules.DefaultPreviewChevron(false));

        Assert.False(DisclosureRowRules.RowExpands(expandable: false, expandOnRowClick: true));
        Assert.False(DisclosureRowRules.RowExpands(expandable: true, expandOnRowClick: false));
        Assert.True(DisclosureRowRules.RowExpands(expandable: true, expandOnRowClick: true));
    }

    [Fact]
    public void T946OnlyRowButtonTakesEnterAndSpace()
    {
        Assert.True(DisclosureRowRules.AcceptsRowKey(rowExpands: true, key: "Enter"));
        Assert.True(DisclosureRowRules.AcceptsRowKey(rowExpands: true, key: " "));
        Assert.False(DisclosureRowRules.AcceptsRowKey(rowExpands: true, key: "Spacebar"));
        Assert.False(DisclosureRowRules.AcceptsRowKey(rowExpands: false, key: "Enter"));
    }

    [Fact]
    public void T947LeadingControlIsButtonOnlyWhenRowDoesNotExpand()
    {
        Assert.Equal(
            DisclosureLeadingControl.Button,
            DisclosureRowRules.LeadingControl(expandable: true, rowExpands: false));
        Assert.Equal(
            DisclosureLeadingControl.Static,
            DisclosureRowRules.LeadingControl(expandable: true, rowExpands: true));
        Assert.Equal(
            DisclosureLeadingControl.Static,
            DisclosureRowRules.LeadingControl(expandable: false, rowExpands: false));

        Assert.True(DisclosureRowRules.LeadingClickStopsPropagation(expandable: true, rowExpands: false));
        Assert.False(DisclosureRowRules.LeadingClickStopsPropagation(expandable: true, rowExpands: true));
    }

    [Fact]
    public void T948OpenStateWinsOverPreviewChevron()
    {
        Assert.Equal(
            DisclosureLeadingGlyph.UpChevron,
            DisclosureRowRules.LeadingGlyph(open: true, previewChevron: false));
        Assert.Equal(
            DisclosureLeadingGlyph.UpChevron,
            DisclosureRowRules.LeadingGlyph(open: true, previewChevron: true));
        Assert.Equal(
            DisclosureLeadingGlyph.PreviewChevron,
            DisclosureRowRules.LeadingGlyph(open: false, previewChevron: true));
        Assert.Equal(
            DisclosureLeadingGlyph.PlainIcon,
            DisclosureRowRules.LeadingGlyph(open: false, previewChevron: false));
    }

    [Fact]
    public void T949CollapsedContentCanStayOpenButExpandedContentCannotStayClosed()
    {
        Assert.True(DisclosureRowRules.ShowCollapsedContent(open: false, keepContentWhenOpen: false));
        Assert.True(DisclosureRowRules.ShowCollapsedContent(open: false, keepContentWhenOpen: true));
        Assert.False(DisclosureRowRules.ShowCollapsedContent(open: true, keepContentWhenOpen: false));
        Assert.True(DisclosureRowRules.ShowCollapsedContent(open: true, keepContentWhenOpen: true));

        Assert.False(DisclosureRowRules.ShowExpandedContent(open: false));
        Assert.True(DisclosureRowRules.ShowExpandedContent(open: true));
    }
}
