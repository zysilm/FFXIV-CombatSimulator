// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#if !PUBLIC_BUILD
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Dalamud.Plugin.Services;
using Serilog;
using Serilog.Events;

namespace CombatSimulator.Core;

/// <summary>
/// Dev-build log decorator: forwards every call to Dalamud's <see cref="IPluginLog"/> and also appends the
/// line to the plugin's own file (<c>pluginConfigs/CombatSimulator/combatsim.log</c>), because dalamud.log
/// stops being written once it hits its per-session size cap. A new file is started at every plugin load
/// (the previous one becomes <c>combatsim.1.log</c>); past <see cref="MaxBytes"/> the file is rotated the
/// same way, so logging never stops. File failures are swallowed: the inner log always gets the call.
/// </summary>
internal sealed class TeeLog : IPluginLog, IDisposable
{
    private const long MaxBytes = 50L * 1024 * 1024;
    private const string FileName = "combatsim.log";
    private const string OldFileName = "combatsim.1.log";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly IPluginLog inner;
    private readonly string path;
    private readonly string oldPath;
    private readonly object gate = new();
    private readonly Timer flushTimer;
    private StreamWriter? writer;
    private long bytesWritten;
    private bool dirty;
    private bool disposed;

    public TeeLog(IPluginLog inner, string directory)
    {
        this.inner = inner;
        path = Path.Combine(directory, FileName);
        oldPath = Path.Combine(directory, OldFileName);
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                OpenFresh();
            }
            catch (Exception ex)
            {
                writer = null;
                inner.Warning(ex, "TeeLog: could not open {Path}; logging to dalamud.log only.", path);
            }
        }
        flushTimer = new Timer(_ => Flush(), null, 1000, 1000);
    }

    // ---- IPluginLog ----

    public ILogger Logger => inner.Logger;

    public LogEventLevel MinimumLogLevel
    {
        get => inner.MinimumLogLevel;
        set => inner.MinimumLogLevel = value;
    }

    public void Fatal(string messageTemplate, params object[] values) { inner.Fatal(messageTemplate, values); Tee(LogEventLevel.Fatal, null, messageTemplate, values); }
    public void Fatal(Exception? exception, string messageTemplate, params object[] values) { inner.Fatal(exception, messageTemplate, values); Tee(LogEventLevel.Fatal, exception, messageTemplate, values); }
    public void Error(string messageTemplate, params object[] values) { inner.Error(messageTemplate, values); Tee(LogEventLevel.Error, null, messageTemplate, values); }
    public void Error(Exception? exception, string messageTemplate, params object[] values) { inner.Error(exception, messageTemplate, values); Tee(LogEventLevel.Error, exception, messageTemplate, values); }
    public void Warning(string messageTemplate, params object[] values) { inner.Warning(messageTemplate, values); Tee(LogEventLevel.Warning, null, messageTemplate, values); }
    public void Warning(Exception? exception, string messageTemplate, params object[] values) { inner.Warning(exception, messageTemplate, values); Tee(LogEventLevel.Warning, exception, messageTemplate, values); }
    public void Information(string messageTemplate, params object[] values) { inner.Information(messageTemplate, values); Tee(LogEventLevel.Information, null, messageTemplate, values); }
    public void Information(Exception? exception, string messageTemplate, params object[] values) { inner.Information(exception, messageTemplate, values); Tee(LogEventLevel.Information, exception, messageTemplate, values); }
    public void Info(string messageTemplate, params object[] values) { inner.Info(messageTemplate, values); Tee(LogEventLevel.Information, null, messageTemplate, values); }
    public void Info(Exception? exception, string messageTemplate, params object[] values) { inner.Info(exception, messageTemplate, values); Tee(LogEventLevel.Information, exception, messageTemplate, values); }
    public void Debug(string messageTemplate, params object[] values) { inner.Debug(messageTemplate, values); Tee(LogEventLevel.Debug, null, messageTemplate, values); }
    public void Debug(Exception? exception, string messageTemplate, params object[] values) { inner.Debug(exception, messageTemplate, values); Tee(LogEventLevel.Debug, exception, messageTemplate, values); }
    public void Verbose(string messageTemplate, params object[] values) { inner.Verbose(messageTemplate, values); Tee(LogEventLevel.Verbose, null, messageTemplate, values); }
    public void Verbose(Exception? exception, string messageTemplate, params object[] values) { inner.Verbose(exception, messageTemplate, values); Tee(LogEventLevel.Verbose, exception, messageTemplate, values); }
    public void Write(LogEventLevel level, Exception? exception, string messageTemplate, params object[] values) { inner.Write(level, exception, messageTemplate, values); Tee(level, exception, messageTemplate, values); }

    // ---- file side ----

    private void Tee(LogEventLevel level, Exception? exception, string messageTemplate, object[]? values)
    {
        if (writer == null || level < inner.MinimumLogLevel)
            return;

        string line;
        try
        {
            var sb = new StringBuilder(128);
            sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
            sb.Append(" [").Append(LevelTag(level)).Append("] ");
            sb.Append(Render(messageTemplate, values));
            sb.Append(Environment.NewLine);
            if (exception != null)
                sb.Append(exception).Append(Environment.NewLine);
            line = sb.ToString();
        }
        catch
        {
            return;
        }

        lock (gate)
        {
            if (disposed || writer == null)
                return;
            try
            {
                writer.Write(line);
                bytesWritten += Utf8NoBom.GetByteCount(line);
                dirty = true;
                if (bytesWritten > MaxBytes)
                    Rotate();
            }
            catch
            {
                // Never let the file side break the caller.
            }
        }
    }

    private string Render(string messageTemplate, object[]? values)
    {
        if (string.IsNullOrEmpty(messageTemplate))
            return messageTemplate ?? string.Empty;
        values ??= Array.Empty<object>();
        try
        {
            // Serilog's own binder: same {Name}/{@Name}/{Name:fmt} handling as dalamud.log.
            if (inner.Logger.BindMessageTemplate(messageTemplate, values, out var template, out var props) && template != null)
                return template.Render(props.ToDictionary(p => p.Name, p => p.Value), CultureInfo.InvariantCulture);
        }
        catch
        {
            // fall through to the raw template
        }
        return values.Length == 0 ? messageTemplate : messageTemplate + " | " + string.Join(", ", values);
    }

    private static string LevelTag(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "VRB",
        LogEventLevel.Debug => "DBG",
        LogEventLevel.Information => "INF",
        LogEventLevel.Warning => "WRN",
        LogEventLevel.Error => "ERR",
        LogEventLevel.Fatal => "FTL",
        _ => "???",
    };

    /// <summary>Moves any existing file to combatsim.1.log and opens an empty one. Caller holds <see cref="gate"/>.</summary>
    private void OpenFresh()
    {
        try
        {
            if (File.Exists(path))
                File.Move(path, oldPath, overwrite: true);
        }
        catch
        {
            // Held by someone without delete sharing: keep appending to it rather than lose logging.
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        bytesWritten = stream.Length;
        writer = new StreamWriter(stream, Utf8NoBom, 64 * 1024) { AutoFlush = false };
        dirty = false;
    }

    /// <summary>Caller holds <see cref="gate"/>.</summary>
    private void Rotate()
    {
        try
        {
            writer?.Flush();
            writer?.Dispose();
        }
        catch
        {
            // ignore
        }
        writer = null;
        try
        {
            OpenFresh();
        }
        catch
        {
            writer = null;
        }
    }

    private void Flush()
    {
        lock (gate)
        {
            if (disposed || writer == null || !dirty)
                return;
            try
            {
                writer.Flush();
                dirty = false;
            }
            catch
            {
                // ignore
            }
        }
    }

    public void Dispose()
    {
        flushTimer.Dispose();
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            try
            {
                writer?.Flush();
                writer?.Dispose();
            }
            catch
            {
                // ignore
            }
            writer = null;
        }
    }
}
#endif
