using System.Text;
using HotChocolate.Types;

namespace HotChocolate.AspNetCore.Tests.Utilities;

public class UploadQuery
{
    public async Task<string> SingleUpload(IFile file)
    {
        var stream = file.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public async Task<FileInfoOutput> SingleInfoUpload(IFile file)
    {
        var stream = file.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return new FileInfoOutput
        {
            Content = await sr.ReadToEndAsync().ConfigureAwait(false),
            ContentType = file.ContentType ?? string.Empty,
            Name = file.Name
        };
    }

    public async Task<string> ObjectUpload(
        InputWithFile input)
    {
        var stream = input.File.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public async Task<string> ListUpload(
        InputWithFile[][] input)
    {
        var stream = input[0][0].File.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public async Task<string> UploadWithText(IFile file, string text)
    {
        var stream = file.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        await sr.ReadToEndAsync().ConfigureAwait(false);
        return text;
    }

    public async Task<string?> NullableUpload(IFile? file)
    {
        if (file is null)
        {
            return null;
        }

        var stream = file.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public async Task<string?> OptionalUpload([GraphQLType(typeof(UploadType))] Optional<IFile> file)
    {
        if (!file.HasValue || file.Value is null)
        {
            return null;
        }

        var stream = file.Value.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public async Task<string> OptionalObjectUpload(InputWithOptionalFile input)
    {
        var stream = input.File.Value!.OpenReadStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    public class FileInfoOutput
    {
        public string? Content { get; init; }
        public string? ContentType { get; init; }
        public string? Name { get; init; }
    }
}

public class InputWithOptionalFile
{
    [GraphQLType(typeof(UploadType))]
    public Optional<IFile> File { get; set; }
}

public class InputWithFile
{
    [GraphQLType<NonNullType<UploadType>>]
    public IFile File { get; set; } = null!;
}
