using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

internal static class SpotifyLogin
{
    internal const string RedirectUri = "http://127.0.0.1:43819/callback";
    internal const string Scopes = "user-read-playback-state user-modify-playback-state playlist-read-private playlist-read-collaborative";


    internal static void OpenBrowser(Uri url) => DesktopLogin.OpenBrowser(url);

    internal static Task<Dictionary<string, string>> AuthorizeAsync(string clientId,
        Action<Uri> openBrowser, CancellationToken ct) =>
        DesktopLogin.AuthorizeAsync(clientId, openBrowser, ct, false, Scopes, RedirectUri);
}
