using Application_Layer.DTOs;
using FluentValidation;

namespace Application_Layer.Validators.ValidationExtensions
{
    public static class FileUploadValidationExtension
    {
        private static readonly string[] AllowedExtensions = [".jpg", ".jpeg", ".png", ".webp"];
        private static readonly string[] AllowedContentTypes = ["image/jpeg", "image/png", "image/webp"];
        private const int MaxFileSizeBytes = 5 * 1024 * 1024;

        public static IRuleBuilderOptions<T, string> MustBeValidImageFileName<T>(this IRuleBuilder<T, string> ruleBuilder)
        {
            return ruleBuilder
                .Must(name => AllowedExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
                .WithMessage("Only .jpg, .jpeg, .png and .webp files are allowed.");
        }

        public static IRuleBuilderOptions<T, string> MustBeValidImageContentType<T>(this IRuleBuilder<T, string> ruleBuilder)
        {
            return ruleBuilder
                .Must(ct => AllowedContentTypes.Contains(ct.ToLowerInvariant()))
                .WithMessage("Invalid content type. Only image files are allowed.");
        }

        public static IRuleBuilderOptions<T, byte[]> MustBeValidImageSize<T>(this IRuleBuilder<T, byte[]> ruleBuilder)
        {
            return ruleBuilder
                .Must(content => content.Length <= MaxFileSizeBytes)
                .WithMessage("File must not exceed 5 MB.");
        }

        /// <summary>
        /// Innehållet måste bära rätt filsignatur (magic bytes) för den deklarerade
        /// filändelsen — filändelse/Content-Type är klientpåståenden, signaturen är inte det.
        /// </summary>
        public static IRuleBuilderOptions<T, FileUploadRequest> MustHaveValidImageSignature<T>(
            this IRuleBuilder<T, FileUploadRequest> ruleBuilder)
        {
            return ruleBuilder
                .Must(file => file is { Content: not null } &&
                    HasMatchingImageSignature(Path.GetExtension(file.FileName).ToLowerInvariant(), file.Content))
                .WithMessage("File content does not match a supported image format.");
        }

        private static bool HasMatchingImageSignature(string extension, byte[] content) => extension switch
        {
            ".jpg" or ".jpeg" => StartsWith(content, [0xFF, 0xD8, 0xFF]),
            ".png" => StartsWith(content, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            ".webp" => content.Length >= 12 &&
                StartsWith(content, "RIFF"u8.ToArray()) &&
                content.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false,
        };

        private static bool StartsWith(byte[] content, byte[] signature) =>
            content.Length >= signature.Length &&
            content.AsSpan(0, signature.Length).SequenceEqual(signature);
    }
}
