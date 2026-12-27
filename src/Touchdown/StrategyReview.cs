namespace Touchdown;

/// <summary>
/// Thinks about the strategy of a long task in the background, while the steps go on. The model that takes the steps
/// writes a strategy at the start and then rarely looks at it again. The task never waits for a review and never fails because of one.
/// </summary>
public sealed class StrategyReview(IModel model, IRunLog log, TaskMemory? memory = null) : IDisposable
{
    /// <summary>Steps between two reviews. The record holds the last 14 turns, so no step stays unseen. Short tasks get none.</summary>
    internal const int Every = 10;

    private readonly CancellationTokenSource _stop = new();
    private Task<Reply<Strategy>>? _running;
    private string _goal = "", _window = "";
    private int _startedAt;

    /// <summary>Puts a finished review into the history and starts the next one when it is due. Returns what the finished one cost.</summary>
    public double Update(int turn, string goal, TaskHistory history, ScreenView view)
    {
        double cost = 0;
        if (_running is { IsCompleted: true } finished)
        {
            _running = null;
            if (finished.IsCompletedSuccessfully)
            {
                var reply = finished.Result;
                cost = reply.Cost;
                // Something the user said since then may have changed what matters.
                bool outdated = goal != _goal;
                log.Write("review", new { turn, startedAt = _startedAt, outdated, strategy = reply.Value.Text, controls = reply.Value.Controls, reply.Cost, reply.Seconds, reply.OutputTokens });
                if (outdated) _startedAt = turn - Every; // look again at once
                else history.SetStrategy(reply.Value.Text, _startedAt);
                // What a control does stays true, whatever the user said.
                foreach (var control in reply.Value.Controls)
                    history.Remember(control);
                memory?.Learn(_window, reply.Value.Controls);
            }
            else
            {
                log.Write("review_failed", new { turn, error = finished.Exception?.GetBaseException().Message });
            }
        }

        if (_running is null && turn - _startedAt >= Every)
        {
            _startedAt = turn;
            _goal = goal;
            _window = view.Window;
            _running = model.ReviewAsync(goal, history.ToString(), view, _stop.Token);
        }
        return cost;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _running?.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // nobody waits for it any more
    }
}
