using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using XIVLauncher.Aria;
using XIVLauncher.Aria.Attributes;

namespace XIVLauncher.Common.Game.Patch.Acquisition.Aria;

public class AriaPatchAcquisitionTask(AriaManager manager, string url, FileInfo target) : PatchAcquisitionTask
{
    private const int MaxStatusFailures = 5;
    private const int StatusPollMs = 500;

    private readonly CancellationTokenSource cts = new();
    private readonly object gidLock = new();
    private string? gid;

    public override async Task StartAsync()
    {
        await manager.AddUri([url], new Dictionary<string, string>
        {
            { "user-agent", Constants.PatcherUserAgent },
            { "out", target.Name },
            { "dir", target.Directory!.FullName },
            { "max-connection-per-server", "8" },
            { "max-tries", "100" },
            { "auto-file-renaming", "false" },
            { "allow-overwrite", "true" },
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
            {
                Log.Error(t.Exception, "[ARIA] Could not send download RPC for {Url}", url);
                OnComplete(AcquisitionResult.Error);
                return;
            }

            bool cancelled;

            lock (this.gidLock)
            {
                this.gid = t.Result;
                cancelled = this.cts.IsCancellationRequested;
            }

            Log.Verbose("[ARIA] GID# {Gid} for {Url}", this.gid, url);

            if (cancelled)
            {
                _ = PauseAsync(this.gid);
                return;
            }

            _ = Task.Run(async () =>
            {
                var failures = 0;

                while (!this.cts.IsCancellationRequested)
                {
                    try
                    {
                        var status = await TryGetStatus(this.gid);

                        if (status == null)
                        {
                            failures++;

                            if (failures >= MaxStatusFailures)
                            {
                                this.OnComplete(AcquisitionResult.Error);
                                return;
                            }

                            Thread.Sleep(StatusPollMs);
                            continue;
                        }

                        failures = 0;

                        if (status.Status == "complete")
                        {
                            Log.Verbose($"[ARIA] GID# {this.gid} for {url} SUCCESS");

                            this.OnComplete(AcquisitionResult.Success);
                            return;
                        }

                        if (status.Status == "removed")
                        {
                            Log.Verbose("[ARIA] GID# {Gid} for {Url} CANCEL", this.gid, url);

                            this.OnComplete(AcquisitionResult.Cancelled);
                            return;
                        }

                        if (status.Status == "error")
                        {
                            Log.Verbose("[ARIA] GID# {Gid} for {Url} FAULTED", this.gid, url);

                            this.OnComplete(AcquisitionResult.Error);
                            return;
                        }

                        this.OnProgressChanged(new AcquisitionProgress
                        {
                            BytesPerSecondSpeed = long.Parse(status.DownloadSpeed),
                            Progress = long.Parse(status.CompletedLength),
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "[ARIA] Failed to handle status for GID# {Gid} ({Url})", this.gid, url);
                        this.OnComplete(AcquisitionResult.Error);
                        return;
                    }

                    Thread.Sleep(StatusPollMs);
                }
            }, this.cts.Token);
        });
    }

    private async Task<AriaStatus?> TryGetStatus(string statusGid)
    {
        try
        {
            return await manager.GetStatus(statusGid);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ARIA] Failed to get status for GID# {Gid} ({Url})", statusGid, url);
            return null;
        }
    }

    public override async Task CancelAsync()
    {
        string? gidToPause;

        lock (this.gidLock)
        {
            this.cts.Cancel();
            gidToPause = this.gid;
        }

        if (gidToPause == null)
        {
            return;
        }

        await PauseAsync(gidToPause);
    }

    private async Task PauseAsync(string gidToPause)
    {
        try
        {
            await manager.PauseTask(gidToPause);
        }
        catch
        {
            // ignored
        }
    }
}
