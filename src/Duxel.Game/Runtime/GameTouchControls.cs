using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public enum GameTouchPhase { Down, Move, Up, Cancel }

/// <summary>Release inside the button to activate it, or set Hold for an immediate, continuous action.</summary>
public readonly record struct GameTouchButton(string Label, GameButtons Action, bool Hold = false);

/// <summary>Reusable per-screen controls. Three actions fit next to a stick. Further actions open in a tray.
/// Without a stick, actions appear in a bottom bar and ordinary touches still reach UI widgets.</summary>
public sealed class GameTouchLayout
{
    public static GameTouchLayout Default { get; } = new([new("A", GameButtons.Primary, true),
        new("B", GameButtons.Secondary), new("Ⅱ", GameButtons.Pause), new("Reset", GameButtons.Reset)]);
    public static GameTouchLayout Direct { get; } = new([], movement: false);

    public IReadOnlyList<GameTouchButton> Buttons { get; }
    public bool Movement { get; }
    public bool Camera { get; }
    public GameButtons Sprint { get; }
    public string? Font { get; }

    public GameTouchLayout(IEnumerable<GameTouchButton> buttons, bool movement = true, bool camera = false,
        GameButtons sprint = default, string? font = null)
    {
        var actions = buttons.ToArray();
        if (actions.Any(b => string.IsNullOrWhiteSpace(b.Label) || b.Action == GameButtons.None))
            throw new ArgumentException("Touch buttons need a label and a non-empty game action.", nameof(buttons));
        Buttons = Array.AsReadOnly(actions);
        Movement = movement;
        Camera = camera;
        Sprint = sprint;
        Font = font;
    }
}

/// <summary>Routes independent contacts into the same fixed-step input as a keyboard and gamepad.
/// Host coordinates are logical pixels, timestamps are monotonic milliseconds.</summary>
public sealed partial class GameTouchControls
{
    private const float Slop = 8;
    private const double LongPress = 500;
    private const int Stick = -1, Look = -2, Pinch = -3, More = -4, Dismiss = -5;
    private readonly record struct Contact(int Control, Vector2 Start, double Time);
    private readonly Dictionary<int, Contact> _contacts = [];
    private GameTouchLayout _layout = GameTouchLayout.Default;
    private UiRect _bounds;
    private bool _tray, _drag, _cancelled, _pinched;
    internal bool DefaultCamera { get; set; }
    private int? _stick, _look, _pinch;
    private Vector2 _move, _pointer, _delta, _second;
    private GameButtons _down, _pressed;
    private float _wheel;
    private bool _hasPointer;
    public bool Enabled { get; private set; }
    public bool MenuOpen => _tray;
    public GameTouchLayout Layout
    {
        get => _layout;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(value, _layout)) return;
            Cancel();
            _layout = value;
        }
    }

    public void Enable(bool enabled = true)
    {
        if (Enabled == enabled) return;
        Cancel();
        Enabled = enabled;
    }

    public void Resize(UiRect bounds)
    {
        if (_bounds == bounds) return;
        Cancel();
        _bounds = bounds;
    }

    public void Cancel()
    {
        _cancelled |= _drag;
        _contacts.Clear();
        _stick = _look = _pinch = null;
        _drag = _pinched = _hasPointer = _tray = false;
        _down = _pressed = 0;
        _move = _delta = default;
        _wheel = 0;
    }

    /// <summary>False lets the host deliver this contact to ordinary controls, including text input.</summary>
    public bool ContactPoint(int id, GameTouchPhase phase, Vector2 point, double milliseconds)
    {
        if (!Enabled || _bounds.Width <= 0 || _bounds.Height <= 0) return false;
        if (phase == GameTouchPhase.Down)
        {
            if (_contacts.ContainsKey(id)) return true;
            int hit = HitTest(point);
            if (hit == Look)
            {
                if (!_layout.Camera && !(DefaultCamera && ReferenceEquals(_layout, GameTouchLayout.Default))) return false;
                if (_pinched && _look == null) hit = Dismiss;
                else if (_look == null)
                {
                    _look = id;
                    _pointer = point;
                    _pinched = false;
                }
                else if (_pinch == null)
                {
                    hit = Pinch;
                    _pinch = id;
                    _second = point;
                    _pinched = true;
                    CancelDrag();
                }
                else hit = Dismiss;
            }
            else if (hit == Stick)
            {
                if (_stick == null) { _stick = id; MoveStick(point); }
                else hit = Dismiss;
            }
            else if (hit >= 0 && _layout.Buttons[hit].Hold)
                _pressed |= _layout.Buttons[hit].Action;
            _contacts.Add(id, new(hit, point, milliseconds));
            RefreshButtons();
            return true;
        }

        if (!_contacts.TryGetValue(id, out var contact)) return false;
        bool cancel = phase == GameTouchPhase.Cancel;
        bool end = phase == GameTouchPhase.Up || cancel;
        int control = contact.Control;
        if (control == Stick)
        {
            if (end) { _stick = null; _move = default; }
            else MoveStick(point);
        }
        else if (control == Look || control == Pinch)
        {
            if (_pinched)
            {
                if (_look != null && _pinch != null && !cancel)
                {
                    float before = Vector2.Distance(_pointer, _second);
                    if (control == Look) _pointer = point;
                    else _second = point;
                    float after = Vector2.Distance(_pointer, _second);
                    if (before > Slop && after > Slop) _wheel += 8 * MathF.Log(after / before);
                }
                if (end)
                {
                    if (control == Look) _look = null;
                    else _pinch = null;
                    if (_look == null && _pinch == null) _pinched = false;
                }
            }
            else
            {
                if (!cancel && (_drag || Vector2.DistanceSquared(point, contact.Start) > Slop * Slop))
                {
                    if (!_drag) _pressed |= GameButtons.AlternatePointer;
                    _drag = true;
                    _delta += point - _pointer;
                    _pointer = point;
                }
                if (end)
                {
                    if (cancel || _drag && _delta == default && (_pressed & GameButtons.AlternatePointer) != 0)
                        CancelDrag();
                    else if (!_drag)
                        _pressed |= milliseconds - contact.Time >= LongPress ? GameButtons.AlternatePointer : GameButtons.Pointer;
                    _hasPointer = !cancel;
                    _look = null;
                    _drag = false;
                }
            }
        }
        else if (end && !cancel && HitTest(point) == control)
        {
            if (control is More or Dismiss)
            {
                bool show = control == More && !_tray;
                if (show || _tray) { Cancel(); _tray = show; }
            }
            else
            {
                var button = _layout.Buttons[control];
                if (!button.Hold) _pressed |= button.Action;
                _tray = false;
            }
        }
        if (end) _contacts.Remove(id);
        RefreshButtons();
        return true;
    }

    private void CancelDrag()
    {
        if (!_drag) return;
        _cancelled = true;
        _drag = false;
        _pressed &= ~GameButtons.AlternatePointer;
        _delta = default;
    }

    private void MoveStick(Vector2 point)
    {
        var v = (point - StickCenter) / (Radius * .72f);
        float length = v.Length();
        _move = length < .14f ? default : length > 1 ? v / length : v;
        _sprint = length >= 1.32f;
    }

    private bool _sprint;
    private void RefreshButtons()
    {
        _down = _drag ? GameButtons.AlternatePointer : 0;
        if (_stick != null && _sprint) _down |= _layout.Sprint;
        foreach (var contact in _contacts.Values)
            if (contact.Control >= 0 && _layout.Buttons[contact.Control] is { Hold: true } button)
                _down |= button.Action;
    }

    internal GameInput Read()
    {
        var input = new GameInput(_move, _pointer, _down, _pressed, Wheel: _wheel,
            Inside: _hasPointer || _look != null && !_pinched)
        {
            Relative = _drag || _delta != default,
            PointerDelta = _delta,
            DragCancelled = _cancelled
        };
        _delta = default;
        _hasPointer = _cancelled = false;
        _pressed = 0;
        _wheel = 0;
        return input;
    }
}
