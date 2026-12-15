using System.Security.Cryptography;
using Sereinwhile.ModelProvider;

namespace Sereinwhile.Chat;

/// <summary>
/// Metadata for one persisted user-message image. The SHA-256 is internal payload
/// binding metadata and is never exposed by the Host DTOs.
/// </summary>
public sealed record ChatMessageImageReference(
    Guid ImageId,
    string MediaType,
    int ByteLength,
    string Sha256);

/// <summary>
/// Decoded image bytes staged with a new user message write. Reads return only
/// <see cref="ChatMessageImageReference"/> metadata; bytes are fetched separately.
/// </summary>
public sealed record ChatImagePayload(Guid ImageId, string MediaType, byte[] Data);

public sealed record ChatMessageImageData(Guid ImageId, string MediaType, byte[] Data);

/// <summary>
/// Shared validation and payload binding for persisted chat images. Bounds match
/// <see cref="ModelImage"/>: at most four PNG/JPEG/WebP/GIF inputs, each with a
/// strict base64 length limit that bounds the returned bytes.
/// </summary>
public static class ChatImage
{
    public const int MaximumBytes = ModelImage.MaximumBase64Length / 4 * 3;
    public const int MaximumPerMessage = ModelImage.MaximumPerMessage;

    public static IReadOnlyList<string> AllowedMediaTypes { get; } =
        ["image/png", "image/jpeg", "image/webp", "image/gif"];

    public static bool TryCreateImage(
        Guid imageId,
        string? mediaType,
        string? base64Data,
        out ChatImagePayload? payload,
        out ChatMessageImageReference? reference)
    {
        payload = null;
        reference = null;
        if (imageId == Guid.Empty
            || !ModelImage.TryCreate(mediaType, base64Data, out ModelImage? image)
            || image is null)
        {
            return false;
        }

        byte[] data;
        try
        {
            data = Convert.FromBase64String(image.Base64Data);
        }
        catch (FormatException)
        {
            return false;
        }

        if (data.Length == 0 || data.Length > MaximumBytes)
        {
            return false;
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(data));
        payload = new ChatImagePayload(imageId, image.MediaType, data);
        reference = new ChatMessageImageReference(imageId, image.MediaType, data.Length, sha256);
        return true;
    }

    public static bool TryCreateImage(
        Guid imageId,
        ModelImage? image,
        out ChatImagePayload? payload,
        out ChatMessageImageReference? reference) =>
        TryCreateImage(imageId, image?.MediaType, image?.Base64Data, out payload, out reference);

    public static bool IsValidReference(ChatMessageImageReference? reference) =>
        reference is not null
        && reference.ImageId != Guid.Empty
        && AllowedMediaTypes.Contains(reference.MediaType, StringComparer.Ordinal)
        && reference.ByteLength is > 0 and <= MaximumBytes
        && reference.Sha256.Length == 64
        && reference.Sha256.All(character => Uri.IsHexDigit(character));

    public static bool PayloadMatchesReference(
        ChatMessageImageReference? reference,
        ChatImagePayload? payload)
    {
        if (!IsValidReference(reference)
            || payload is null
            || payload.ImageId != reference!.ImageId
            || !string.Equals(payload.MediaType, reference.MediaType, StringComparison.Ordinal)
            || payload.Data is null
            || payload.Data.Length != reference.ByteLength
            || !string.Equals(
                Convert.ToHexString(SHA256.HashData(payload.Data)),
                reference.Sha256,
                StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Compares ordered image payload identity (media type, byte length and content
    /// hash). Image ids are assigned per accepted message and are not part of the
    /// idempotency payload.
    /// </summary>
    public static bool ImagesMatch(
        IReadOnlyList<ChatMessageImageReference>? left,
        IReadOnlyList<ChatMessageImageReference>? right)
    {
        IReadOnlyList<ChatMessageImageReference> first = left ?? [];
        IReadOnlyList<ChatMessageImageReference> second = right ?? [];
        if (first.Count != second.Count)
        {
            return false;
        }

        for (int index = 0; index < first.Count; index++)
        {
            ChatMessageImageReference a = first[index];
            ChatMessageImageReference b = second[index];
            if (!string.Equals(a.MediaType, b.MediaType, StringComparison.Ordinal)
                || a.ByteLength != b.ByteLength
                || !string.Equals(a.Sha256, b.Sha256, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
