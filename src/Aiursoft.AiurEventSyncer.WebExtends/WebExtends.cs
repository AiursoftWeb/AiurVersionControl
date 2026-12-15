using System.Net.WebSockets;
using Aiursoft.AiurEventSyncer.ConnectionProviders.Models;
using Aiursoft.AiurEventSyncer.Models;
using Aiursoft.AiurObserver.WebSocket.Server;
using Aiursoft.AiurObserver;
using Aiursoft.AiurStore.Tools;
using Microsoft.AspNetCore.Http;

namespace Aiursoft.AiurEventSyncer.WebExtends
{
    public static class ActionBuilder
    {
        private sealed class ConnectionState
        {
            public bool Closed;
        }

        public static async Task RepositoryAsync<T>(this HttpContext context, Repository<T> repository, string startPosition)
        {
            var socket = await context.AcceptWebSocketClient();
            var sendLock = new SemaphoreSlim(1, 1);
            var state = new ConnectionState();
            ISubscription repoSubscription = null;
            ISubscription clientSubscription = null;

            try
            {
                await sendLock.WaitAsync(context.RequestAborted);
                try
                {
                    var (firstPullResult, subscription) = repository.SnapshotAndSubscribe(startPosition, async newCommits =>
                    {
                        if (Volatile.Read(ref state.Closed))
                        {
                            return;
                        }
                        try
                        {
                            await sendLock.WaitAsync(context.RequestAborted);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        try
                        {
                            if (!Volatile.Read(ref state.Closed) && socket.Connected)
                            {
                                await socket.Send(JsonTools.Serialize(newCommits));
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            // Ignore. This happens when the client closes the connection.
                        }
                        catch (WebSocketException)
                        {
                            // Ignore. This happens when the client closes the connection.
                        }
                        finally
                        {
                            sendLock.Release();
                        }
                    });
                    repoSubscription = subscription;
                    await socket.Send(JsonTools.Serialize(firstPullResult));
                }
                finally
                {
                    sendLock.Release();
                }

                clientSubscription = socket.Subscribe(pushedCommits =>
                {
                    var model = JsonTools.Deserialize<PushModel<T>>(pushedCommits);
                    repository.OnPushed(model.Commits);
                    return Task.CompletedTask;
                });

                await socket.Listen(context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                // Ignore. This happens when the client closes the connection.
            }
            finally
            {
                Volatile.Write(ref state.Closed, true);
                repoSubscription?.Unsubscribe();
                clientSubscription?.Unsubscribe();
                if (socket.Connected)
                {
                    await socket.Close(context.RequestAborted);
                }
            }
        }
    }
}
