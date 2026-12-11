using System;
using System.Numerics;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles;

[Serializable, NetSerializable, DataDefinition]
public partial struct VehicleTurretPreviewOffset
{
    [DataField]
    public Vector2 BaseOffset;

    [DataField]
    public bool UseDirectional;

    [DataField]
    public Vector2 North;

    [DataField]
    public Vector2 East;

    [DataField]
    public Vector2 South;

    [DataField]
    public Vector2 West;

    public static VehicleTurretPreviewOffset FromTurret(VehicleTurretComponent turret)
    {
        var offset = new VehicleTurretPreviewOffset
        {
            BaseOffset = turret.PixelOffset,
            UseDirectional = turret.UseDirectionalOffsets,
        };

        if (offset.UseDirectional)
        {
            offset.North = turret.PixelOffsetNorth;
            offset.East = turret.PixelOffsetEast;
            offset.South = turret.PixelOffsetSouth;
            offset.West = turret.PixelOffsetWest;
        }

        return offset;
    }

    public readonly VehicleTurretPreviewOffset Combine(VehicleTurretPreviewOffset child)
    {
        return new VehicleTurretPreviewOffset
        {
            BaseOffset = BaseOffset + child.BaseOffset,
            UseDirectional = UseDirectional || child.UseDirectional,
            North = North + child.North,
            East = East + child.East,
            South = South + child.South,
            West = West + child.West,
        };
    }

    public readonly Vector2 GetPixels(Direction direction)
    {
        if (!UseDirectional)
            return BaseOffset;

        var normalized = direction.ToAngle().Theta % MathHelper.TwoPi;
        if (normalized < 0d)
            normalized += MathHelper.TwoPi;

        var segment = MathHelper.PiOver2;
        var index = (int) Math.Floor(normalized / segment) & 3;
        var t = (float) ((normalized - index * segment) / segment);

        var current = BaseOffset + GetDirectionalOffset(index);
        var next = BaseOffset + GetDirectionalOffset((index + 1) & 3);
        return Vector2.Lerp(current, next, t);
    }

    private readonly Vector2 GetDirectionalOffset(int index)
    {
        return index switch
        {
            0 => South,
            1 => East,
            2 => North,
            3 => West,
            _ => Vector2.Zero,
        };
    }
}
