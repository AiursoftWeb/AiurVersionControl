using Aiursoft.AiurEventSyncer.Abstract;
using Aiursoft.AiurEventSyncer.Models;
using Aiursoft.AiurEventSyncer.Tools;
using Aiursoft.AiurObserver;

namespace Aiursoft.AiurEventSyncer.ConnectionProviders
{
    public class FakeConnection<T> : IConnectionProvider<T>
    {
        private readonly IRepository<T> _fakeRemoteRepository;
        private ISubscription _subscription;
        public event Action OnReconnecting;

        public FakeConnection(IRepository<T> localRepository)
        {
            _fakeRemoteRepository = localRepository;
        }

        public Task<bool> Upload(List<Commit<T>> commits)
        {
            _fakeRemoteRepository.OnPushed(commits);
            return Task.FromResult(true);
        }

        public Task<List<Commit<T>>> Download(string pointer)
        {
            return Task.FromResult(_fakeRemoteRepository.Commits.GetCommitsAfterId<Commit<T>, T>(pointer).ToList());
        }

        public async Task PullAndMonitor(Func<List<Commit<T>>, Task> onData, Func<string> startPositionFactory, Func<Task> onConnected, bool monitorInCurrentThread)
        {
            var deliveryLock = new SemaphoreSlim(1, 1);
            await deliveryLock.WaitAsync();
            try
            {
                List<Commit<T>> pulledData;
                if (_fakeRemoteRepository is Repository<T> repo)
                {
                    var (snapshot, subscription) = repo.SnapshotAndSubscribe(startPositionFactory(), async newCommits =>
                    {
                        await deliveryLock.WaitAsync();
                        try
                        {
                            if (newCommits.Any())
                            {
                                await onData(newCommits);
                            }
                        }
                        finally
                        {
                            deliveryLock.Release();
                        }
                    });
                    pulledData = snapshot;
                    _subscription = subscription;
                }
                else
                {
                    _subscription = _fakeRemoteRepository.AppendCommitsHappened.Subscribe(async newCommits =>
                    {
                        await deliveryLock.WaitAsync();
                        try
                        {
                            if (newCommits.Any())
                            {
                                await onData(newCommits);
                            }
                        }
                        finally
                        {
                            deliveryLock.Release();
                        }
                    });
                    pulledData = await Download(startPositionFactory());
                }

                if (pulledData.Any())
                {
                    await onData(pulledData);
                }
            }
            finally
            {
                deliveryLock.Release();
            }

            await onConnected();
            if (monitorInCurrentThread)
            {
                await Task.Delay(int.MaxValue);
            }
        }

        public Task Disconnect()
        {
            OnReconnecting?.Invoke();
            _subscription?.Unsubscribe();
            return Task.CompletedTask;
        }
    }
}
