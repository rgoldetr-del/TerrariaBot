// TerrariaBot: клиентская часть («тело» бота).
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using Microsoft.Xna.Framework;
using Terraria.DataStructures;
using TrProtocol.Models;
using TrProtocol.NetPackets;

namespace TerrariaBot.Client;

/// Примечание.
/// Собственная физика тела на 60 Гц: AABB 20x42, гравитация/прыжок/ходьба с ванильными
/// параметрами игрока (OriginalRunSpeed=3, RunAcceleration=0.08, RunSlowdown=0.2,
/// Gravity=0.4, MaxFallSpeed=10, JumpSpeed=5.01, удержание прыжка 15 тиков).
/// Не использует серверные типы Terraria: только TileGrid и TrProtocol-пакеты.
/// Примечание.
internal sealed class PlayerBody
{
    public const int BoxWidth = 20;
    public const int BoxHeight = 42;

    private const float Gravity = 0.4f;
    private const float MaxFallSpeed = 10f;
    private const float RunSpeed = 3f;
    private const float RunAcceleration = 0.08f;
    private const float RunSlowdown = 0.2f;
    private const float JumpSpeed = 5.01f;
    private const int JumpHoldTicks = 15;
    private const float StepUpLimit = 10f;
    private const float Epsilon = 0.01f;
    private const int DoorRepeatMs = 600;
    private const ushort TallGateClosedType = 388;

    private readonly TileGrid _grid;
    private readonly Dictionary<long, long> _doorRequestAt = new();

    private int _jumpHoldTicks;
    // A held jump input must not retrigger automatically on every landing.
    private bool _jumpInputConsumed;

    /// Примечание.Верхний левый угол хитбокса 20x42.</summary>
    public Vector2 Position;

    /// Примечание.Скорость в пикселях за тик (60 Гц).</summary>
    public Vector2 Velocity;

    public bool Grounded;
    public bool FacingRight = true;

    // режим ожидания).
    public bool ControlLeft;
    public bool ControlRight;
    public bool ControlJump;
    public bool ControlDown;

    /// <summary>Запрос на открытие двери, который нужно отправить серверу после тика.</summary>
    public ChangeDoor? PendingDoor { get; private set; }

    public PlayerBody(TileGrid grid)
    {
        _grid = grid;
    }

    public Vector2 Center => new(Position.X + BoxWidth / 2f, Position.Y + BoxHeight / 2f);

    /// <summary>Сброс тела в точку (верхний левый угол хитбокса), например при спавне/респавне.</summary>
    public void PlaceAt(Vector2 topLeft)
    {
        Position = topLeft;
        Velocity = new Vector2(0f, 0f);
        Grounded = false;
        _jumpHoldTicks = 0;
        _jumpInputConsumed = false;
        PendingDoor = null;
    }

    /// <summary>Забрать запрос на открытие двери (и очистить его).</summary>
    public ChangeDoor? TakePendingDoor()
    {
        ChangeDoor? request = PendingDoor;
        PendingDoor = null;
        return request;
    }

    public void ClearControls()
    {
        ControlLeft = false;
        ControlRight = false;
        ControlJump = false;
        ControlDown = false;
    }

    /// <summary>Applies the local knockback impulse caused by a confirmed hit.</summary>
    public void ApplyKnockback(float horizontalImpulse, float verticalImpulse)
    {
        if (!float.IsFinite(horizontalImpulse) || !float.IsFinite(verticalImpulse)) return;

        Velocity = new Vector2(
            Math.Clamp(Velocity.X + horizontalImpulse, -10f, 10f),
            Math.Clamp(Math.Min(Velocity.Y, verticalImpulse), -10f, MaxFallSpeed));

        if (verticalImpulse < 0f)
        {
            Grounded = false;
            _jumpHoldTicks = JumpHoldTicks;
        }
    }

    /// <summary>Один физический тик 1/60 с.</summary>
    public void Tick(long nowMs)
    {
        PendingDoor = null;

        // Горизонтальная скорость: ускорение/замедление как у обычного игрока.
        int dir = (ControlRight ? 1 : 0) - (ControlLeft ? 1 : 0);
        if (dir != 0)
        {
            FacingRight = dir > 0;
            float accel = RunAcceleration;
            if (Velocity.X * dir < 0f) accel += RunSlowdown;
            Velocity.X += accel * dir;
            if (Velocity.X > RunSpeed) Velocity.X = RunSpeed;
            if (Velocity.X < -RunSpeed) Velocity.X = -RunSpeed;
        }
        else
        {
            Velocity.X = Approach(Velocity.X, 0f, RunSlowdown);
        }

        // Jump is edge-triggered: keeping the key down extends one jump, but
        // cannot start another jump when the body lands.
        if (!ControlJump)
            _jumpInputConsumed = false;
        if (ControlJump && Grounded && !_jumpInputConsumed)
        {
            _jumpInputConsumed = true;
            Velocity.Y = -JumpSpeed;
            Grounded = false;
            _jumpHoldTicks = 0;
        }

        bool holdingJump = ControlJump && !Grounded && Velocity.Y < 0f && _jumpHoldTicks < JumpHoldTicks;
        if (holdingJump) _jumpHoldTicks++;
        float gravity = holdingJump ? Gravity * 0.5f : Gravity;
        Velocity.Y += gravity;
        if (Velocity.Y > MaxFallSpeed) Velocity.Y = MaxFallSpeed;

        // Горизонтальное движение с упором в твёрдые блоки/закрытые двери.
        bool wasGrounded = Grounded;
        if (Velocity.X != 0f)
        {
            bool blocked = MoveX(Velocity.X, nowMs);
            if (blocked) Velocity.X = 0f;
        }

        // Подъём на склон/полублок при движении по земле.
        if (wasGrounded && Grounded)
        {
            if (TryStepUp()) Grounded = true;
        }

        // Вертикальное движение: пол, платформы, полублоки, склоны, потолок.
        Grounded = false;
        if (Velocity.Y != 0f)
        {
            bool hit = MoveY(Velocity.Y, out bool floorHit);
            if (hit)
            {
                if (Velocity.Y > 0f && floorHit) Grounded = true;
                Velocity.Y = 0f;
            }
        }

        // Gravity uses fractional pixels, so collision can be missed for one tick when
        // the feet are exactly on a surface. Probe a small distance down to keep Grounded
        // stable for movement planning and jump input.
        // Unknown tiles block falling, but they are not a floor. Only an actual
        // loaded collision surface may set Grounded; otherwise the bot can hover
        // forever at the edge of an unloaded section.
        if (!Grounded && Velocity.Y >= 0f &&
            CollidesY(Position.Y, Position.Y + 0.5f, movingUp: false, out bool hasKnownSupport) &&
            hasKnownSupport)
        {
            Grounded = true;
            Velocity.Y = 0f;
        }
    }

    private static float Approach(float value, float target, float delta)
    {
        if (value < target) return Math.Min(value + delta, target);
        if (value > target) return Math.Max(value - delta, target);
        return value;
    }

    private bool MoveX(float dx, long nowMs)
    {
        int sign = dx > 0f ? 1 : -1;
        float remaining = Math.Abs(dx);
        while (remaining > 0f)
        {
            float step = Math.Min(1f, remaining);
            float newX = Position.X + sign * step;
            if (CollidesX(newX, nowMs)) return true;
            Position.X = newX;
            remaining -= step;
        }
        return false;
    }

    private bool CollidesX(float newX, long nowMs)
    {
        float right = newX + BoxWidth;
        float bottom = Position.Y + BoxHeight;
        int minX = (int)Math.Floor(newX / 16f);
        int maxX = (int)Math.Floor((right - Epsilon) / 16f);
        int minY = (int)Math.Floor(Position.Y / 16f);
        int maxY = (int)Math.Floor((bottom - Epsilon) / 16f);

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                if (!_grid.TryGetTile(tx, ty, out TileData t)) return true;
                if (!TileGrid.IsActive(t)) continue;
                if (TileGrid.IsDoor(t))
                {
                    RequestDoor(tx, ty, t, nowMs);
                    return true;
                }
                if (IsFullSolid(t)) return true;
            }
        }
        return false;
    }

    private bool MoveY(float dy, out bool floorHit)
    {
        floorHit = false;
        int sign = dy > 0f ? 1 : -1;
        float remaining = Math.Abs(dy);
        while (remaining > 0f)
        {
            float step = Math.Min(1f, remaining);
            float newY = Position.Y + sign * step;
            if (CollidesY(Position.Y, newY, sign < 0, out bool knownFloorHit))
            {
                if (sign > 0 && knownFloorHit) floorHit = true;
                return true;
            }
            Position.Y = newY;
            remaining -= step;
        }
        return false;
    }

    private bool CollidesY(float oldY, float newY, bool movingUp, out bool floorHit)
    {
        floorHit = false;
        float oldBottom = oldY + BoxHeight;
        float newTop = newY;
        float newBottom = newY + BoxHeight;
        float left = Position.X;
        float right = Position.X + BoxWidth;
        int minX = (int)Math.Floor(left / 16f);
        int maxX = (int)Math.Floor((right - Epsilon) / 16f);
        int minY = (int)Math.Floor(newTop / 16f);
        int maxY = (int)Math.Floor((newBottom - Epsilon) / 16f);

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                // Unknown cells remain solid barriers for movement, but are never
                // considered support surfaces until their real tile data arrives.
                if (!_grid.TryGetTile(tx, ty, out TileData t)) return true;
                if (!TileGrid.IsActive(t)) continue;

                if (TileGrid.IsDoor(t) || IsFullSolid(t))
                {
                    float tileTop = ty * 16f;
                    if (!movingUp && oldBottom <= tileTop + Epsilon && newBottom > tileTop)
                        floorHit = true;
                    return true;
                }
                if (movingUp) continue;

                if (t.Slope == 1 || t.Slope == 2)
                {
                    float surface = SlopeTop(t, tx, ty, Position.X);
                    if (oldBottom <= surface + Epsilon && newBottom > surface)
                    {
                        floorHit = true;
                        return true;
                    }
                    continue;
                }

                if (t.HalfBrick)
                {
                    float surface = ty * 16f + 8f;
                    if (oldBottom <= surface + Epsilon && newBottom > surface)
                    {
                        floorHit = true;
                        return true;
                    }
                    continue;
                }

                if (TileGrid.IsPlatform(t))
                {
                    float surface = ty * 16f;
                    if (oldBottom <= surface + Epsilon && newBottom > surface)
                    {
                        floorHit = true;
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>Подъём на склон/полублок (не более 10 px за тик), если сверху нет сплошного блока.</summary>
    private bool TryStepUp()
    {
        float feetY = Position.Y + BoxHeight;
        float left = Position.X;
        float right = Position.X + BoxWidth;
        int minX = (int)Math.Floor((left + Epsilon) / 16f);
        int maxX = (int)Math.Floor((right - Epsilon) / 16f);
        int minY = (int)Math.Floor((feetY - StepUpLimit - 1f) / 16f);
        int maxY = (int)Math.Floor(feetY / 16f);

        float best = float.MaxValue;
        bool found = false;

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                if (!_grid.TryGetTile(tx, ty, out TileData t) || !TileGrid.IsActive(t)) continue;
                float surface;
                if (t.Slope == 1 || t.Slope == 2)
                    surface = SlopeTop(t, tx, ty, Position.X);
                else if (t.HalfBrick)
                    surface = ty * 16f + 8f;
                else
                    continue;

                if (surface < feetY - 0.001f && surface >= feetY - StepUpLimit && surface < best)
                {
                    best = surface;
                    found = true;
                }
            }
        }

        if (!found) return false;
        float targetY = best - BoxHeight;
        if (CollidesFullAt(Position.X, targetY)) return false;
        Position.Y = targetY;
        if (Velocity.Y > 0f) Velocity.Y = 0f;
        return true;
    }

    /// <summary>Занят ли прямоугольник телом сплошными блоками/дверями/нижними склонами.</summary>
    private bool CollidesFullAt(float x, float y)
    {
        float right = x + BoxWidth;
        float bottom = y + BoxHeight;
        int minX = (int)Math.Floor(x / 16f);
        int maxX = (int)Math.Floor((right - Epsilon) / 16f);
        int minY = (int)Math.Floor(y / 16f);
        int maxY = (int)Math.Floor((bottom - Epsilon) / 16f);

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                if (!_grid.TryGetTile(tx, ty, out TileData t)) return true;
                if (!TileGrid.IsActive(t)) continue;
                if (IsFullSolid(t)) return true;
            }
        }
        return false;
    }

    private static bool IsFullSolid(in TileData t)
    {
        if (!TileGrid.IsActive(t)) return false;
        if (TileGrid.IsDoor(t)) return true;
        // Нижние склоны (3,4) считаем сплошными, верхние (1,2) — проходимыми пандусами.
        if (t.Slope >= 3) return true;
        if (t.Slope != 0 || t.HalfBrick) return false;
        return TileGrid.IsSolid(t) && !TileGrid.IsPlatform(t);
    }

    /// <summary>
    /// Высота поверхности верхнего склона в тайле (1 — подъём вправо, 2 — подъём влево),
    /// формулы как в Terraria.Collision.SlopeCollision.
/// Примечание.
    private static float SlopeTop(in TileData t, int tx, int ty, float posX)
    {
        float tileBottom = ty * 16f + 16f;
        float offset;
        if (t.Slope == 1)
            offset = Math.Clamp(posX - tx * 16f, 0f, 16f);
        else
            offset = Math.Clamp((tx + 1) * 16f - (posX + BoxWidth), 0f, 16f);
        return tileBottom - offset;
    }

    private void RequestDoor(int tx, int ty, in TileData tile, long nowMs)
    {
        long key = ((long)tx << 32) | (uint)ty;
        if (_doorRequestAt.TryGetValue(key, out long last) && nowMs - last < DoorRepeatMs) return;
        _doorRequestAt[key] = nowMs;

        // Сервер трактует Direction != 0 как +1 (дверь толкают вправо), 0 как -1.
        byte direction = (byte)(Position.X + BoxWidth / 2f < tx * 16f + 8f ? 1 : 0);
        DoorAction action = tile.Type == TallGateClosedType ? DoorAction.OpenTallGate : DoorAction.OpenDoor;
        PendingDoor = new ChangeDoor
        {
            ChangeType = action,
            Position = new Point16((short)tx, (short)ty),
            Direction = direction,
        };
    }
}
