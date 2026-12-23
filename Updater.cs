// Updates the app from this project's GitHub releases.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class Release
{
    public Version Version;
    public string Url;
    public string Sha256;
}

static class Updater
{
    const string Repo = "smh-94/windowsnotif"; // must be public for the update check to work
    const string AssetName = "ToastCorner.exe";

    static string ExePath { get { return Application.ExecutablePath; } }
    static string OldPath { get { return ExePath + ".old"; } }
    static string NewPath { get { return ExePath + ".new"; } }

    // Looks for a newer release in the background, then calls done(release, error) on the UI thread.
    // Both are null when the app is up to date.
    public static void Check(Control ui, Action<Release, string> done)
    {
        InBackground(ui, delegate
        {
            string json;
            using (WebClient web = Connect())
                json = web.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
            Release latest = Parse(json);
            return latest.Version > Current ? latest : null;
        }, done);
    }

    // Downloads and verifies a release, swaps it in and starts it.
    // On success calls done(release, null), and the caller should exit.
    public static void Install(Control ui, Release release, Action<Release, string> done)
    {
        InBackground(ui, delegate
        {
            using (WebClient web = Connect()) web.DownloadFile(release.Url, NewPath);
            if (HashFile(NewPath) != release.Sha256)
            {
                File.Delete(NewPath);
                throw new InvalidDataException("The download didn't match its checksum, so it was discarded.");
            }

            // Windows allows renaming a running program, but not overwriting it
            File.Delete(OldPath);
            File.Move(ExePath, OldPath);
            try
            {
                File.Move(NewPath, ExePath);
                Process.Start(ExePath, "/updated");
            }
            catch (Exception)
            {
                // Put the working version back
                File.Delete(ExePath);
                File.Move(OldPath, ExePath);
                throw;
            }
            return release;
        }, done);
    }

    // Removes the previous version left behind by an update.
    public static void CleanUp()
    {
        try { File.Delete(OldPath); }
        catch (IOException) { } // still closing: the next start removes it
        catch (UnauthorizedAccessException) { }
    }

    public static Version Current
    {
        get
        {
            Version v = typeof(Updater).Assembly.GetName().Version;
            return new Version(v.Major, v.Minor, v.Build);
        }
    }

    public static Release Parse(string json)
    {
        Dictionary<string, object> data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        Release release = new Release();
        release.Version = new Version(((string)data["tag_name"]).TrimStart('v'));

        foreach (Dictionary<string, object> asset in (System.Collections.IEnumerable)data["assets"])
        {
            if ((string)asset["name"] != AssetName) continue;
            release.Url = (string)asset["browser_download_url"];
            object digest;
            asset.TryGetValue("digest", out digest);
            string text = digest as string;
            if (text != null && text.StartsWith("sha256:")) release.Sha256 = text.Substring(7).ToLowerInvariant();
        }

        if (release.Url == null) throw new InvalidDataException("The latest release has no " + AssetName + ".");
        if (!release.Url.StartsWith("https://github.com/" + Repo + "/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The latest release points to an unexpected address.");
        if (release.Sha256 == null) throw new InvalidDataException("The latest release has no checksum.");
        return release;
    }

    static string HashFile(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream file = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
    }

    static WebClient Connect()
    {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2, off by default in .NET 4
        WebClient web = new WebClient();
        web.Headers[HttpRequestHeader.UserAgent] = "ToastCorner"; // GitHub requires one
        return web;
    }

    static void InBackground(Control ui, Func<Release> work, Action<Release, string> done)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            Release result = null;
            string error = null;
            try { result = work(); }
            catch (Exception e) { error = Describe(e); }
            ui.BeginInvoke((MethodInvoker)delegate { done(result, error); });
        });
    }

    static string Describe(Exception e)
    {
        WebException web = e as WebException;
        HttpWebResponse response = web == null ? null : web.Response as HttpWebResponse;
        if (response != null && response.StatusCode == HttpStatusCode.NotFound)
            return "No public release was found on GitHub.";
        return e.Message;
    }
}
