using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

internal interface ILibraryStore
{
    string? Read(string name);
    void Write(string name, string? value);
    bool HasRemovalMarker(string name);
    void SetRemovalMarker(string name, bool pending);
}

internal interface IPlaybackLibrary : IDisposable
{
    bool Connected { get; }
    // Rotates on a committed sign-in or revocation, never on token refresh.
    CancellationToken Authorization => default;
    Task<LibraryPage> QueueAsync(CancellationToken ct);
    Task<LibraryPage> PlaylistsAsync(CancellationToken ct);
    void Disconnect();
}

// The wire protocol only carries opaque handles to these local operations.
// No URL, device identifier, account token or playlist URI comes from a phone.
internal sealed record LibraryPage(IReadOnlyList<LibraryRow> Items,
    Func<CancellationToken, Task<LibraryPage>>? More = null, string? Hint = null);

internal sealed record LibraryRow(string Title, string? Artist = null, bool Current = false,
    Func<CancellationToken, Task>? Play = null, Func<CancellationToken, Task<LibraryPage>>? Open = null);

internal sealed class LibraryException(string code, string? hint = null) : Exception(code)
{
    internal string Code { get; } = code;
    internal string? Hint { get; } = hint;
}
