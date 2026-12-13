using API_Layer.Controllers;
using Application_Layer.Commands.ServiceCommands.UploadServiceImage;
using Application_Layer.Commands.UserCommands.Avatar.UploadMyAvatar;
using Application_Layer.DTOs;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace Test_Layer.ServiceTests.ServiceUnitTests;

/// <summary>
/// Pre-pilot filhärdning: filinnehållet måste bära rätt magic bytes för sin
/// deklarerade ändelse (ändelse/Content-Type är klientpåståenden), och båda
/// upload-endpointsen måste avvisa stora kroppar innan de buffras i minnet.
/// </summary>
[TestFixture]
public class ImageUploadHardeningTests
{
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] WebpBytes =
        [.."RIFF"u8, 0x24, 0x00, 0x00, 0x00, .."WEBP"u8, 1, 2, 3];

    private static UploadServiceImageCommand ServiceUpload(string fileName, string contentType, byte[] content) =>
        new(Guid.NewGuid(), new FileUploadRequest(fileName, contentType, content));

    [TestCase("bild.png", "image/png", true)]
    [TestCase("bild.jpg", "image/jpeg", false)]
    [TestCase("bild.webp", "image/webp", false)]
    public void Png_content_is_accepted_only_under_png_extension(string fileName, string contentType, bool expectedValid)
    {
        var result = new UploadServiceImageValidator()
            .Validate(ServiceUpload(fileName, contentType, PngBytes));

        Assert.That(result.IsValid, Is.EqualTo(expectedValid), string.Join("; ",
            result.Errors.Select(error => error.ErrorMessage)));
    }

    [Test]
    public void Each_supported_format_passes_with_its_matching_signature()
    {
        var validator = new UploadServiceImageValidator();

        Assert.Multiple(() =>
        {
            Assert.That(validator.Validate(ServiceUpload("a.png", "image/png", PngBytes)).IsValid, Is.True);
            Assert.That(validator.Validate(ServiceUpload("a.jpg", "image/jpeg", JpegBytes)).IsValid, Is.True);
            Assert.That(validator.Validate(ServiceUpload("a.jpeg", "image/jpeg", JpegBytes)).IsValid, Is.True);
            Assert.That(validator.Validate(ServiceUpload("a.webp", "image/webp", WebpBytes)).IsValid, Is.True);
        });
    }

    [Test]
    public void Arbitrary_bytes_with_image_name_and_content_type_are_rejected()
    {
        // Klassisk smuggling: körbart/okänt innehåll döpt till .png med rätt Content-Type.
        var result = new UploadServiceImageValidator()
            .Validate(ServiceUpload("innocent.png", "image/png", [0x4D, 0x5A, 1, 2, 3]));

        Assert.Multiple(() =>
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Errors.Select(error => error.ErrorMessage),
                Does.Contain("File content does not match a supported image format."));
        });
    }

    [Test]
    public void Avatar_validator_enforces_the_same_signature_rule()
    {
        var validator = new UploadMyAvatarCommandValidator();
        var userId = Guid.NewGuid().ToString();

        var valid = validator.Validate(new UploadMyAvatarCommand(
            userId, new FileUploadRequest("me.png", "image/png", PngBytes)));
        var forged = validator.Validate(new UploadMyAvatarCommand(
            userId, new FileUploadRequest("me.png", "image/png", [1, 2, 3])));

        Assert.Multiple(() =>
        {
            Assert.That(valid.IsValid, Is.True, string.Join("; ",
                valid.Errors.Select(error => error.ErrorMessage)));
            Assert.That(forged.IsValid, Is.False);
        });
    }

    [TestCase(typeof(ServiceController), "UploadImage")]
    [TestCase(typeof(MeController), "UploadAvatar")]
    public void Upload_actions_enforce_request_size_limits_before_buffering(Type controller, string actionName)
    {
        var action = controller.GetMethod(actionName)
            ?? throw new InvalidOperationException($"{controller.Name}.{actionName} missing.");

        var sizeLimit = action.GetCustomAttribute<RequestSizeLimitAttribute>();
        var formLimits = action.GetCustomAttribute<RequestFormLimitsAttribute>();

        Assert.Multiple(() =>
        {
            Assert.That(sizeLimit, Is.Not.Null,
                $"{controller.Name}.{actionName} måste ha [RequestSizeLimit] — den buffrar hela kroppen i minnet");
            Assert.That(formLimits, Is.Not.Null);
            Assert.That(formLimits!.MultipartBodyLengthLimit,
                Is.EqualTo(UploadLimits.MaxImageUploadRequestBytes));
        });
    }
}
