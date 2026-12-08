using System;

namespace FrogHub.Services;

public static class RadialMath
{
    public const double CanvasSize = 360.0;
    public const double CenterXY = 180.0;
    public const double InnerRadius = 54.0;
    public const double OuterRadius = 146.0;
    public const double GlowRadius = 149.0;
    public const double DeadzoneRadius = 50.0;
    public const double RingClickOuterRadius = 158.0;

    public static int ComputeHoveredSector(
        int physX,
        int physY,
        double centerPhysX,
        double centerPhysY,
        double scaleX,
        double scaleY,
        int itemCount)
    {
        if (itemCount <= 0)
        {
            return -1;
        }

        var dist = ComputeLogicalDistance(physX, physY, centerPhysX, centerPhysY, scaleX, scaleY);
        if (dist < DeadzoneRadius)
        {
            return -1;
        }

        var sx = Math.Max(0.5, scaleX);
        var sy = Math.Max(0.5, scaleY);
        var dx = (physX - centerPhysX) / sx;
        var dy = (physY - centerPhysY) / sy;

        var stepDeg = 360.0 / itemCount;
        var angleDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        var normalized = (angleDeg + 90.0 + (stepDeg / 2.0) + 360.0) % 360.0;
        return (int)(normalized / stepDeg) % itemCount;
    }

    public static bool IsPointOnRing(
        int physX,
        int physY,
        double centerPhysX,
        double centerPhysY,
        double scaleX,
        double scaleY)
    {
        var dist = ComputeLogicalDistance(physX, physY, centerPhysX, centerPhysY, scaleX, scaleY);
        return dist >= DeadzoneRadius && dist <= RingClickOuterRadius;
    }

    public static bool IsPointInsideCenterHub(
        int physX,
        int physY,
        double centerPhysX,
        double centerPhysY,
        double scaleX,
        double scaleY)
    {
        var dist = ComputeLogicalDistance(physX, physY, centerPhysX, centerPhysY, scaleX, scaleY);
        return dist < DeadzoneRadius;
    }

    public static bool IsPointInsideOuterBounds(
        int physX,
        int physY,
        double centerPhysX,
        double centerPhysY,
        double scaleX,
        double scaleY)
    {
        var dist = ComputeLogicalDistance(physX, physY, centerPhysX, centerPhysY, scaleX, scaleY);
        return dist <= RingClickOuterRadius;
    }

    public static (int leftPx, int topPx) ComputeClampedTopLeft(
        int physX,
        int physY,
        int widthPx,
        int heightPx,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        var leftPx = physX - widthPx / 2;
        var topPx = physY - heightPx / 2;
        var maxLeft = Math.Max(workLeft, workRight - widthPx);
        var maxTop = Math.Max(workTop, workBottom - heightPx);
        return (Math.Clamp(leftPx, workLeft, maxLeft), Math.Clamp(topPx, workTop, maxTop));
    }

    private static double ComputeLogicalDistance(
        int physX,
        int physY,
        double centerPhysX,
        double centerPhysY,
        double scaleX,
        double scaleY)
    {
        var sx = Math.Max(0.5, scaleX);
        var sy = Math.Max(0.5, scaleY);
        var dx = (physX - centerPhysX) / sx;
        var dy = (physY - centerPhysY) / sy;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
