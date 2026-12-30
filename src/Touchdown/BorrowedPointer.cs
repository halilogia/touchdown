namespace Touchdown;

/// <summary>
/// The pointer belongs to the user. Touchdown borrows it for a click or drag and puts it back where the user had it.
/// If the user moves the pointer more than <see cref="TolerancePx"/> pixels from where Touchdown left it, it is never yanked back.
/// </summary>
public sealed class BorrowedPointer(Func<(int X, int Y)> getPos, Action<int, int> setPos)
{
    /// <summary>Maximum drift in pixels that still counts as the spot where Touchdown left the pointer.</summary>
    public const int TolerancePx = 4;

    private readonly Lock _lock = new();
    private (int X, int Y)? _home;
    private (int X, int Y) _left;
    private bool _hasLeft;
    private bool _mayGo;
    private int _turn;

    /// <summary>
    /// Marks the start of a Touchdown pointer action.
    /// If the pointer is still where Touchdown left it, the original user home position is preserved.
    /// </summary>
    public void Take()
    {
        lock (_lock)
        {
            _turn++;
            _mayGo = false;
            var here = getPos();
            if (_home is null || !_hasLeft || !IsWhereItWasLeft(here))
                _home = here;
        }
    }

    /// <summary>
    /// Records where Touchdown left the pointer and returns a turn token for <see cref="GiveBack"/>.
    /// Pass <paramref name="stays"/> when what is under the pointer only stays open while hovered.
    /// </summary>
    public int Leave(int x, int y, bool stays = false)
    {
        lock (_lock)
        {
            _left = (x, y);
            _hasLeft = true;
            _mayGo = !stays;
            return _turn;
        }
    }

    /// <summary>
    /// Returns the pointer to the user's home position if <paramref name="turn"/> is still current
    /// and the user has not moved it away from where Touchdown left it.
    /// </summary>
    public void GiveBack(int turn)
    {
        lock (_lock)
        {
            if (turn != _turn || _home is not { } home || !_hasLeft)
                return;

            _home = null;
            _hasLeft = false;
            _mayGo = false;

            if (IsWhereItWasLeft(getPos()))
                setPos(home.X, home.Y);
        }
    }

    /// <summary>
    /// Called once the screen settles after Touchdown's last step.
    /// If <paramref name="broughtMore"/> is true (for example, a hover menu appeared), the pointer stays put
    /// until a subsequent settle brings nothing more.
    /// </summary>
    public void ScreenIsAtRest(bool broughtMore = false)
    {
        lock (_lock)
        {
            if (broughtMore)
                _turn++;
            else if (_mayGo)
                GiveBack(_turn);
        }
    }

    /// <summary>Clears any borrowed home state and invalidates pending <see cref="GiveBack"/> tokens.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _turn++;
            _home = null;
            _left = default;
            _hasLeft = false;
            _mayGo = false;
        }
    }

    private bool IsWhereItWasLeft((int X, int Y) here)
    {
        long dx = (long)here.X - _left.X;
        long dy = (long)here.Y - _left.Y;
        return dx * dx + dy * dy <= TolerancePx * TolerancePx;
    }
}
