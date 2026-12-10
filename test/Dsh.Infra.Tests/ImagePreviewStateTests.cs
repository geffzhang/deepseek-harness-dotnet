namespace Dsh.Infra.Tests;

public class ImagePreviewStateTests
{
    [Fact]
    public void T954SourceObservationStartsLoadingAndIgnoresSameSource()
    {
        var preview = new ImagePreviewState();
        Assert.Equal(ImagePreviewPhase.Loading, preview.Phase);
        Assert.Null(preview.Source);

        Assert.True(preview.Observe("/one.png"));
        Assert.Equal("/one.png", preview.Source);
        Assert.False(preview.Observe("/one.png"));
        Assert.Equal(ImagePreviewPhase.Loading, preview.Phase);
    }

    [Fact]
    public void T955LoadMakesImageReadyAndRemovesStatus()
    {
        var preview = new ImagePreviewState();
        preview.Observe("/one.png");
        preview.MarkReady();

        Assert.Equal(ImagePreviewPhase.Ready, preview.Phase);
        Assert.True(preview.ShowImage);
        Assert.True(preview.ImageReady);
        Assert.False(preview.ShowStatus);
        Assert.False(preview.ShowSpinner);
        Assert.Equal(string.Empty, preview.StatusLabel("Loading image", "Image unavailable"));
    }

    [Fact]
    public void T956FailureHidesImageAndFailedPreviewCannotLoadAgain()
    {
        var preview = new ImagePreviewState();
        preview.Observe("/one.png");
        preview.MarkFailed();

        Assert.Equal(ImagePreviewPhase.Failed, preview.Phase);
        Assert.False(preview.ShowImage);
        Assert.False(preview.ImageReady);
        Assert.True(preview.ShowStatus);
        Assert.False(preview.ShowSpinner);
        Assert.Equal("Image unavailable", preview.StatusLabel("Loading image", "Image unavailable"));

        preview.MarkReady();
        Assert.Equal(ImagePreviewPhase.Failed, preview.Phase);
    }

    [Fact]
    public void T957ReadyCanStillFailAndSourceChangeResetsToLoading()
    {
        var preview = new ImagePreviewState();
        preview.Observe("/one.png");
        preview.MarkReady();
        preview.MarkFailed();
        Assert.Equal(ImagePreviewPhase.Failed, preview.Phase);

        Assert.True(preview.Observe("/two.png"));
        Assert.Equal(ImagePreviewPhase.Loading, preview.Phase);
        Assert.True(preview.ShowImage);
        Assert.True(preview.ShowSpinner);
        Assert.Equal("Loading image", preview.StatusLabel("Loading image", "Image unavailable"));
    }

    [Fact]
    public void T958SameSourceDoesNotReopenAFailedOrReadyPreview()
    {
        var failed = new ImagePreviewState();
        failed.Observe("/one.png");
        failed.MarkFailed();
        Assert.False(failed.Observe("/one.png"));
        Assert.Equal(ImagePreviewPhase.Failed, failed.Phase);

        var ready = new ImagePreviewState();
        ready.Observe("/two.png");
        ready.MarkReady();
        Assert.False(ready.Observe("/two.png"));
        Assert.Equal(ImagePreviewPhase.Ready, ready.Phase);
    }
}
