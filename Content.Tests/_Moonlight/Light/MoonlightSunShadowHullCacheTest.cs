using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Content.Client._Moonlight.Light;
using NUnit.Framework;
using Robust.Shared.Maths;
using Robust.Shared.Physics;

namespace Content.Tests._Moonlight.Light;

[TestFixture]
public sealed class MoonlightSunShadowHullCacheTest
{
    private static Vector2[] Square() =>
    [
        new(-0.5f, -0.5f),
        new(0.5f, -0.5f),
        new(0.5f, 0.5f),
        new(-0.5f, 0.5f),
    ];

    [Test]
    public void IdenticalCastersShareGeometryWithoutRetainingTheirPointArrays()
    {
        var cache = new MoonlightSunShadowHullCache();
        var points = Square();
        var rotation = Angle.FromDegrees(37);
        var direction = new Vector2(1.25f, -0.5f);
        var first = cache.GetHull(points, rotation, direction).Span;
        var second = cache.GetHull(Square(), rotation, direction).Span;

        Assert.That(Unsafe.AreSame(ref MemoryMarshal.GetReference(first), ref MemoryMarshal.GetReference(second)), Is.True);
        Assert.That(cache.Count, Is.EqualTo(1));

        points[0] = new Vector2(-0.8f, -0.7f);
        AssertMatchesUncached(cache, points, rotation, direction);
        AssertMatchesUncached(cache, Square(), rotation, direction);
    }

    [Test]
    public void DirectionAndRotationInvalidateIndependently()
    {
        var cache = new MoonlightSunShadowHullCache();
        var points = Square();
        AssertMatchesUncached(cache, points, Angle.Zero, Vector2.UnitX);
        AssertMatchesUncached(cache, points, Angle.Zero, -Vector2.UnitY * 2f);
        AssertMatchesUncached(cache, points, Angle.FromDegrees(37), -Vector2.UnitY * 2f);
        AssertMatchesUncached(cache, points, Angle.Zero, Vector2.UnitX);
    }

    [Test]
    public void ChangingSunRotationAndShapeMatchesTheOriginalHullExactly()
    {
        var cache = new MoonlightSunShadowHullCache(4);
        var points = Square();
        for (var i = 0; i < 200; i++)
        {
            var rotation = Angle.FromDegrees(i * 7.25);
            var direction = new Vector2(MathF.Sin(i * 0.13f) * 4f, MathF.Cos(i * 0.17f) * 2f);
            points[0] = new Vector2(-0.5f - i % 3 * 0.1f, -0.5f);
            AssertMatchesUncached(cache, points, rotation, direction);
        }

        Assert.That(cache.Count, Is.EqualTo(4));
    }

    [Test]
    public void DegenerateAndShortExtrusionsPreservePhysicsHullWelding()
    {
        var cache = new MoonlightSunShadowHullCache();
        Vector2[] collinear = [Vector2.Zero, Vector2.UnitX, Vector2.UnitX * 2f];
        AssertMatchesUncached(cache, collinear, Angle.Zero, Vector2.Zero);
        AssertMatchesUncached(cache, Square(), Angle.Zero, new Vector2(0.001f, 0.001f));
        AssertMatchesUncached(cache, Square(), Angle.FromDegrees(90), Vector2.Zero);
    }

    [Test]
    public void CachedDirectionsDoNotAllocateAfterWarmup()
    {
        var cache = new MoonlightSunShadowHullCache(4);
        var points = Square();
        for (var i = 0; i < 4; i++)
            cache.GetHull(points, Angle.Zero, new Vector2(i, 1));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            cache.GetHull(points, Angle.Zero, new Vector2(i % 4, 1));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(allocated, Is.Zero);
        Assert.That(cache.Count, Is.EqualTo(4));
    }

    private static void AssertMatchesUncached(MoonlightSunShadowHullCache cache, Vector2[] points, Angle rotation, Vector2 direction)
    {
        var extruded = new Vector2[points.Length * 2];
        for (var i = 0; i < points.Length; i++)
        {
            extruded[i] = rotation.RotateVec(points[i]);
            extruded[points.Length + i] = extruded[i] + direction;
        }

        var expected = PhysicsHull.ComputePoints(extruded, extruded.Length).ToArray();
        var actual = cache.GetHull(points, rotation, direction).ToArray();
        Assert.That(actual, Is.EqualTo(expected));
    }
}
