using System.Threading.Channels;

namespace KeyboardCommander;

public interface IActionRunner { Task<string> Run(ActionStep step, string originDevice, CancellationToken token); }
public sealed record ExecutionResult(bool Success, string Message);
public sealed class ActionEngine : IDisposable
{
    private sealed record Work(Assignment Assignment, TaskCompletionSource<ExecutionResult> Completion, int Generation, CancellationToken DeviceToken);
    private readonly Channel<Work> _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(16) { SingleReader = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly HashSet<Guid> _pending = [];
    private readonly object _sync = new();
    private readonly Dictionary<string, CancellationTokenSource> _deviceTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly IActionRunner _runner;
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource _current = new();
    private bool _paused, _disposed;
    private int _generation;
    public event Action<ExecutionResult>? Completed;
    public ActionEngine(IActionRunner runner) { _runner = runner; _ = Task.Run(Consume); }
    public Task<ExecutionResult> Submit(Assignment assignment)
    {
        lock (_sync)
        {
            if (_disposed || _paused) return Task.FromResult(new ExecutionResult(false, "Назначения временно отключены."));
            var error = Rules.Assignment(assignment); if (error != "") return Task.FromResult(new ExecutionResult(false, error));
            if (!_pending.Add(assignment.Id)) return Task.FromResult(new ExecutionResult(false, "Это действие уже выполняется."));
            var deviceToken = CancellationToken.None;
            if (!assignment.GlobalHotkey && assignment.DevicePath != "")
            { if (!_deviceTokens.TryGetValue(assignment.DevicePath, out var device)) _deviceTokens[assignment.DevicePath] = device = new(); deviceToken = device.Token; }
            var completion = new TaskCompletionSource<ExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queue.Writer.TryWrite(new(assignment.Copy(), completion, _generation, deviceToken))) { _pending.Remove(assignment.Id); completion.SetResult(new(false, "Очередь действий заполнена.")); }
            return completion.Task;
        }
    }
    private async Task Consume()
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                CancellationToken token;
                lock (_sync)
                {
                    if (work.Generation != _generation || _paused || work.DeviceToken.IsCancellationRequested) { _pending.Remove(work.Assignment.Id); work.Completion.TrySetResult(new(false, "Действие отменено до запуска.")); continue; }
                    token = _current.Token;
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token, work.DeviceToken); timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var completed = 0; var message = "Действие выполнено."; ExecutionResult result;
                try
                {
                    foreach (var step in work.Assignment.Steps)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (step.DelayMilliseconds > 0) await Task.Delay(step.DelayMilliseconds, timeout.Token).ConfigureAwait(false);
                        message = await _runner.Run(step, work.Assignment.GlobalHotkey ? "" : work.Assignment.DevicePath, timeout.Token).ConfigureAwait(false); completed++;
                    }
                    result = new(true, message);
                }
                catch (OperationCanceledException) { result = new(false, "Выполнение отменено. Уже выполненные действия не отменяются автоматически."); }
                catch (InvalidOperationException e) { result = new(false, (completed > 0 ? $"Выполнено действий: {completed}. Последовательность прервана. " : "") + e.Message); }
                catch { result = new(false, "Не удалось выполнить назначение. Проверьте параметры, доступность программы и устройств."); }
                lock (_sync) _pending.Remove(work.Assignment.Id);
                work.Completion.TrySetResult(result);
                try { Completed?.Invoke(result); } catch { }
            }
        }
        catch (OperationCanceledException) { }
    }
    public void Pause(bool pause)
    {
        lock (_sync)
        {
            _paused = pause;
            if (pause)
            {
                _generation++;
                _current.Cancel();
                while (_queue.Reader.TryRead(out var work)) { _pending.Remove(work.Assignment.Id); work.Completion.TrySetResult(new(false, "Действие отменено до запуска.")); }
            }
            else if (_current.IsCancellationRequested) _current = new();
        }
    }
    public void CancelDevice(string path)
    {
        lock (_sync) if (_deviceTokens.Remove(path, out var token)) token.Cancel();
    }
    public void Dispose()
    {
        lock (_sync) { if (_disposed) return; _disposed = true; }
        Pause(true); _shutdown.Cancel(); _queue.Writer.TryComplete();
        lock (_sync) { foreach (var token in _deviceTokens.Values) token.Cancel(); _deviceTokens.Clear(); }
    }
}
