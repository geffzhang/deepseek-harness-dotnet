namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>附件包类型、提交流转联合与稳定错误码判定的行为测试（§1092）。</summary>
public sealed class AttachmentTypesTests
{
    private sealed class ForeignCodedError(string code) : Exception(code), IAttachmentCodedError
    {
        public string Code { get; } = code;
    }

    [Theory]
    [InlineData(AttachmentErrorCodes.TooManyImages, true)]
    [InlineData(AttachmentErrorCodes.ImagesTooLarge, true)]
    [InlineData(AttachmentErrorCodes.UnsupportedImageType, true)]
    [InlineData(AttachmentErrorCodes.InvalidImageBase64, true)]
    [InlineData(AttachmentErrorCodes.InvalidImage, true)]
    [InlineData(AttachmentErrorCodes.ImageTypeMismatch, true)]
    [InlineData(AttachmentErrorCodes.ImageTooLarge, true)]
    [InlineData(AttachmentErrorCodes.ImageTooManyPixels, true)]
    [InlineData(AttachmentErrorCodes.ImageDimensionTooLarge, true)]
    [InlineData(AttachmentErrorCodes.InvalidFileBase64, false)]
    [InlineData(AttachmentErrorCodes.InvalidAttachmentRef, false)]
    [InlineData(AttachmentErrorCodes.AttachmentCorrupt, false)]
    [InlineData(AttachmentErrorCodes.AttachmentWriteFailed, false)]
    [InlineData(AttachmentErrorCodes.AttachmentNotFound, false)]
    [InlineData(AttachmentErrorCodes.AttachmentReadFailed, false)]
    [InlineData(AttachmentErrorCodes.AttachmentProjectionUnsupported, false)]
    [InlineData(AttachmentErrorCodes.AttachmentFilesUnsupported, false)]
    public void ErrorCodes_ClassifyAllSeventeenCodesIntoAdmissionAndStorageSets(string code, bool imageAdmission)
    {
        var error = new AttachmentException("failure", code);
        Assert.True(AttachmentErrorCodes.IsAttachmentError(error));
        Assert.Equal(imageAdmission, AttachmentErrorCodes.IsImageAdmissionError(error));
        Assert.Equal(imageAdmission, AttachmentErrorCodes.IsImageAdmissionError(new ForeignCodedError(code)));
        Assert.True(AttachmentErrorCodes.IsAttachmentError(new ForeignCodedError(code)));
    }

    [Fact]
    public void ErrorCodes_RejectUnknownCodesNonCodedExceptionsAndNull()
    {
        Assert.False(AttachmentErrorCodes.IsAttachmentError(null));
        Assert.False(AttachmentErrorCodes.IsImageAdmissionError(null));
        Assert.False(AttachmentErrorCodes.IsAttachmentError(new InvalidOperationException("boom")));
        Assert.False(AttachmentErrorCodes.IsImageAdmissionError(new InvalidOperationException("boom")));
        Assert.False(AttachmentErrorCodes.IsAttachmentError(new AttachmentException("failure", "SOMETHING_ELSE")));
        Assert.False(AttachmentErrorCodes.IsImageAdmissionError(new AttachmentException("failure", "SOMETHING_ELSE")));
        Assert.False(AttachmentErrorCodes.IsAttachmentError(new ForeignCodedError("SOMETHING_ELSE")));
        Assert.False(AttachmentErrorCodes.IsImageAdmissionError(new ForeignCodedError("SOMETHING_ELSE")));
    }

    [Fact]
    public void EncodedPayloads_PreserveWireFieldsAndOptionalNames()
    {
        var file = new EncodedFileAttachment("QUJD", "notes.bin");
        var unnamedFile = new EncodedFileAttachment("QUJD");
        Assert.Equal("QUJD", file.Data);
        Assert.Equal("notes.bin", file.Name);
        Assert.Null(unnamedFile.Name);
        Assert.Equal(file, new EncodedFileAttachment("QUJD", "notes.bin"));
        Assert.NotEqual(file, unnamedFile);

        var image = new EncodedImageAttachment(ImageMediaType.Png, "iVBORw0KGgo=", "pixel.png");
        var unnamedImage = new EncodedImageAttachment(ImageMediaType.Webp, "UklGRg==");
        Assert.Equal(ImageMediaType.Png, image.MediaType);
        Assert.Equal("iVBORw0KGgo=", image.Data);
        Assert.Equal("pixel.png", image.Name);
        Assert.Null(unnamedImage.Name);
        Assert.Equal(ImageMediaType.Webp, unnamedImage.MediaType);
    }

    [Fact]
    public void PromptContentParts_AreAnAttachmentAdmissionSubsetAndFilePartIsNotPromptContent()
    {
        PromptTextPart text = new("hello");
        PromptImagePart image = new(ImageMediaType.Jpeg, "/9j/AA==", "photo.jpg");
        AttachmentFilePart file = new(new FileAttachmentRef(new AttachmentId("sha256:" + new string('a', 64)), "notes.bin", 3));

        AttachmentAdmissionPart asTextBase = text;
        AttachmentAdmissionPart asImageBase = image;
        AttachmentAdmissionPart asFileBase = file;

        Assert.IsAssignableFrom<PromptContentPart>(asTextBase);
        Assert.IsAssignableFrom<PromptContentPart>(asImageBase);
        Assert.IsNotAssignableFrom<PromptContentPart>(asFileBase);
        Assert.Equal("hello", text.Text);
        Assert.Equal(ImageMediaType.Jpeg, image.MediaType);
        Assert.Equal("/9j/AA==", image.Data);
        Assert.Equal("photo.jpg", image.Name);
        Assert.Equal("notes.bin", file.Attachment.Name);
        Assert.Equal(text, new PromptTextPart("hello"));
        Assert.NotEqual<PromptContentPart>(text, new PromptImagePart(ImageMediaType.Png, "aGVsbG8="));
    }

    [Fact]
    public void AdmittedParts_CarryOnlyDurableReferencesAndKeepClosedUnionShape()
    {
        var imageRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('b', 64)),
            ImageMediaType.Png,
            90,
            1,
            1,
            "pixel.png");
        var fileRef = new FileAttachmentRef(
            new AttachmentId("sha256:" + new string('c', 64)),
            "notes.bin",
            3);
        AdmittedPromptContentPart text = new AdmittedTextPart("hello");
        AdmittedPromptContentPart image = new AdmittedImagePart(imageRef);
        AdmittedPromptContentPart file = new AdmittedFilePart(fileRef);

        Assert.Equal("hello", Assert.IsType<AdmittedTextPart>(text).Text);
        Assert.Equal(imageRef, Assert.IsType<AdmittedImagePart>(image).Attachment);
        Assert.Equal(fileRef, Assert.IsType<AdmittedFilePart>(file).Attachment);

        var rendered = new[] { text, image, file }.Select(part => part switch
        {
            AdmittedTextPart value => "text:" + value.Text,
            AdmittedImagePart value => "image:" + value.Attachment.AttachmentId.Value,
            AdmittedFilePart value => "file:" + value.Attachment.Name,
            _ => throw new InvalidOperationException("unexpected admitted part"),
        }).ToArray();
        Assert.Equal(
            ["text:hello", "image:sha256:" + new string('b', 64), "file:notes.bin"],
            rendered);
    }
}
