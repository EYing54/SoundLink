using System;
using System.IO;
using System.Security;

namespace SoundLink.Providers;

internal enum RemovalState { None, Pending, Unconfirmed }

// Each provider serializes access with its account lock. An outstanding removal
// blocks both reading old credentials and saving a newly issued grant.
internal sealed class StoredAuthorization(ILibraryStore store, string name)
{
    internal RemovalState Removal { get; private set; }

    internal string? Load()
    {
        try
        {
            if (store.HasRemovalMarker(name)) Removal = RemovalState.Pending;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Removal = RemovalState.Unconfirmed;
        }
        return Removal == RemovalState.None ? store.Read(name) : null;
    }

    internal void Save(string value)
    {
        if (Removal != RemovalState.None)
            throw new LibraryException("FAILED", "请先在电脑上重试清除旧授权。");
        store.Write(name, value);
    }

    internal void Remove()
    {
        // Mark first so an interrupted deletion cannot silently reconnect at startup.
        // A read-only directory may still allow deleting the credential itself.
        try
        {
            if (!store.HasRemovalMarker(name)) store.SetRemovalMarker(name, true);
            Removal = RemovalState.Pending;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Removal = RemovalState.Unconfirmed;
        }
        try
        {
            store.Write(name, null);
            // Even if cleaning up the marker fails, the grant itself is gone.
            Removal = RemovalState.Pending;
            store.SetRemovalMarker(name, false);
            Removal = RemovalState.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Keep the retry state. The in-memory account is already disabled.
        }
    }
}
