// TerrariaBot: исполнитель пути тела — двигает индекс waypoint и выставляет контролы PlayerBody.
using Microsoft.Xna.Framework;
namespace TerrariaBot.Client;

internal sealed class PathExecutor
{
    private const int AdvanceRangePx = 40;
    private List<Point>? _path; private int _index;
    public string State { get; private set; } = "idle";
    public Point Target { get; private set; }
    internal int CurrentIndex => _index;

    public void SetPath(List<Point>? path, Point target)
    {
        _path = path; _index = 0; Target = target;
        State = path == null ? "failed" : path.Count == 0 ? "arrived" : "moving";
    }
    public void UpdateTarget(Point target)
    {
        if (Target == target) return;
        int dx = target.X - Target.X, dy = target.Y - Target.Y;
        if (_path != null)
        {
            if (_path.Count == 0)
            {
                _path.Add(target);
            }
            else if (State == "arrived")
            {
                var end = _path[^1];
                _path.Add(new Point(end.X + dx, end.Y + dy));
            }
            else
            {
                var end = _path[^1];
                _path[^1] = new Point(end.X + dx, end.Y + dy);
            }
            if (_index < _path.Count) State = "moving";
        }
        Target = target;
    }
    public void Clear() { _path = null; _index = 0; State = "idle"; }

    public void Tick(PlayerBody body)
    {
        if (_path == null) { body.ClearControls(); return; }
        if (_index >= _path.Count) { State = "arrived"; body.ClearControls(); return; }
        var pt = _path[_index];
        var tc = new Vector2(pt.X * 16 + 8, pt.Y * 16 + 8);
        if (Vector2.DistanceSquared(body.Center, tc) <= AdvanceRangePx * AdvanceRangePx)
        {
            _index++;
            if (_index >= _path.Count) { State = "arrived"; body.ClearControls(); return; }
            pt = _path[_index]; tc = new Vector2(pt.X * 16 + 8, pt.Y * 16 + 8);
        }
        float dx = tc.X - body.Center.X, dy = tc.Y - body.Center.Y;
        body.ControlLeft = dx < -4; body.ControlRight = dx > 4;
        body.ControlJump = dy < -8;
        body.ControlDown = dy > 24 && !body.ControlJump;
        State = "moving";
    }
}