// TerrariaBot: совместимый геометрический хелпер для гибридного планировщика.
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using Microsoft.Xna.Framework;

namespace FakePlayer;

internal static class DummyWork
{
    internal static Vector2 BoxEdge(Vector2 target, Vector2 center, float stopTiles)
    {
        Vector2 delta = target - center;
        if (delta == Vector2.Zero) return target;
        delta.Normalize();
        return target - delta * (Math.Max(0f, stopTiles) * 16f);
    }
}
