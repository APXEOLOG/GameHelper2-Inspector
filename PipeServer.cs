// <copyright file="PipeServer.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace Inspector
{
    using System.Collections.Concurrent;
    using System.IO.Pipes;
    using System.Text;
    using System.Text.Json.Nodes;

    /// <summary>
    ///     Named pipe server. Requests are newline-delimited JSON objects
    ///     <c>{"id":1,"method":"status","params":{}}</c>; each gets one JSON line back.
    ///     The pipe uses <see cref="PipeOptions.CurrentUserOnly" />: only processes running as the
    ///     same Windows user as the overlay can connect (the game runs as a different user).
    ///     Requests are queued and executed on the render thread by <see cref="Drain" />.
    /// </summary>
    internal sealed class PipeServer : IDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
        private readonly ConcurrentQueue<Pending> queue = new();
        private readonly CancellationTokenSource cts = new();
        private readonly string pipeName;
        private readonly Func<string, JsonObject, JsonNode?> handler;
        private readonly Task loop;

        public PipeServer(string pipeName, Func<string, JsonObject, JsonNode?> handler)
        {
            this.pipeName = pipeName;
            this.handler = handler;
            this.loop = Task.Run(this.AcceptLoop);
        }

        public long Served { get; private set; }

        public string LastError { get; private set; } = string.Empty;

        public bool ClientConnected { get; private set; }

        /// <summary>Runs queued requests on the calling (render) thread within a time budget.</summary>
        public void Drain(int budgetMs)
        {
            var start = Environment.TickCount64;
            while (this.queue.TryDequeue(out var p))
            {
                JsonObject response;
                try
                {
                    response = new JsonObject { ["id"] = p.Id?.DeepClone(), ["result"] = this.handler(p.Method, p.Params) };
                }
                catch (Exception ex)
                {
                    response = new JsonObject { ["id"] = p.Id?.DeepClone(), ["error"] = $"{ex.GetType().Name}: {ex.Message}" };
                    this.LastError = ex.Message;
                }

                this.Served++;
                p.Done.TrySetResult(response.ToJsonString());
                if (Environment.TickCount64 - start > budgetMs) break;
            }
        }

        public void Dispose()
        {
            this.cts.Cancel();
            while (this.queue.TryDequeue(out var p)) p.Done.TrySetCanceled();
            try { this.loop.Wait(2000); } catch { }
            this.cts.Dispose();
        }

        private async Task AcceptLoop()
        {
            var token = this.cts.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(
                        this.pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    this.ClientConnected = true;
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" };
                    while (!token.IsCancellationRequested && pipe.IsConnected)
                    {
                        var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                        if (line == null) break;
                        if (line.Length == 0) continue;
                        var reply = await this.Handle(line, token).ConfigureAwait(false);
                        await writer.WriteLineAsync(reply.AsMemory(), token).ConfigureAwait(false);
                        await writer.FlushAsync(token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    this.LastError = ex.Message;
                    try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
                }
                finally
                {
                    this.ClientConnected = false;
                }
            }
        }

        private async Task<string> Handle(string line, CancellationToken token)
        {
            JsonNode? id = null;
            try
            {
                var req = JsonNode.Parse(line)?.AsObject() ?? throw new InvalidDataException("empty request");
                id = req["id"]?.DeepClone();
                var method = req["method"]?.GetValue<string>() ?? throw new InvalidDataException("missing method");
                var pars = req["params"] as JsonObject ?? new JsonObject();
                var pending = new Pending(id, method, (JsonObject)pars.DeepClone());
                this.queue.Enqueue(pending);
                var done = await Task.WhenAny(pending.Done.Task, Task.Delay(RequestTimeout, token)).ConfigureAwait(false);
                if (done == pending.Done.Task) return await pending.Done.Task.ConfigureAwait(false);
                return new JsonObject
                {
                    ["id"] = id?.DeepClone(),
                    ["error"] = "timed out: the overlay is not rendering (Inspector disabled, rendering toggled off, or overlay paused)",
                }.ToJsonString();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new JsonObject { ["id"] = id?.DeepClone(), ["error"] = $"{ex.GetType().Name}: {ex.Message}" }.ToJsonString();
            }
        }

        private sealed record Pending(JsonNode? Id, string Method, JsonObject Params)
        {
            public TaskCompletionSource<string> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
