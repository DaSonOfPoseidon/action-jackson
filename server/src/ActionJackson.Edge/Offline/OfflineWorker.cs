namespace ActionJackson.Edge.Offline;

// Runs the snapshot refresher, the health probe and the replay of the queue for as long as the edge runs. None of the loops ever ends with an
// exception (each logs what goes wrong and goes on), so a failure here cannot stop the host, which is what an unhandled exception in a
// background service does.
internal sealed class OfflineWorker(SnapshotRefresher refresher, ApiHealth health, OfflineReplayer replayer) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(
            Task.Run(() => refresher.RunAsync(stoppingToken), stoppingToken),
            Task.Run(() => health.RunAsync(stoppingToken), stoppingToken),
            Task.Run(() => replayer.RunAsync(stoppingToken), stoppingToken));
}
