using System.Collections.Generic;
using Fortified;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Militarmagier
{
    /// <summary>
    /// How the broom's world flight (FFF's CompWorldFlight) looks: the flier rides their broom side-on, the
    /// way a witch would. Goes on a <see cref="BroomFlightLeaving"/> or <see cref="BroomFlightIncoming"/>
    /// skyfaller, next to FFF's WorldFlightEffectExtension, which must set rotatePawn so the rider leans
    /// with the skyfaller's rotationCurve.
    ///
    /// The flight path is the skyfaller's own xPositionCurve (cells along the ground, forward), zPositionCurve
    /// (height in cells) and rotationCurve (lean in degrees, positive = nose down), all written for a rider
    /// facing east; the skyfaller mirrors them for a rider facing west. Give the skyfaller speed 0, or
    /// vanilla's straight drop pod line is added on top of the curves.
    /// </summary>
    public class BroomRideExtension : DefModExtension
    {
        /// <summary>Where the broom sits on the rider, in the rider's frame: x forward, z up.</summary>
        public Vector3 broomOffset = new Vector3(0.2f, 0f, -0.18f);

        /// <summary>Draw the broom just behind the rider's body, so the body hides its middle and the rider sits astride it.</summary>
        public bool broomBehindRider = true;

        /// <summary>Height of the hover bob in cells, over TimeInAnimation. Null = no bob.</summary>
        public SimpleCurve bobCurve;

        public int bobPeriodTicks = 40;

        /// <summary>
        /// The shadow follows the rider along the ground, growing and fading with height the way a vanilla drop
        /// pod's does with ticksToImpact. This many ticks per cell of height.
        /// </summary>
        public float shadowTicksPerCell = 15f;

        /// <summary>
        /// Flecks in the rider's frame, mirrored and leaned with the rider: offset x forward and z up,
        /// velocityAngle 90 forward and 270 backward. atGround = on the ground under the rider.
        /// </summary>
        public List<BroomRideFleck> riderFlecks;

        /// <summary>Landing only: flecks thrown once on the landing cell as the rider steps down.</summary>
        public List<BroomRideFleck> touchdownFlecks;

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors())
            {
                yield return error;
            }
            foreach (List<BroomRideFleck> list in new[] { riderFlecks, touchdownFlecks })
            {
                if (list == null)
                {
                    continue;
                }
                foreach (BroomRideFleck fleck in list)
                {
                    if (fleck?.fleckDef == null)
                    {
                        yield return "BroomRideExtension: a fleck entry has no fleckDef.";
                    }
                }
            }
        }
    }

    /// <summary>FFF's flight fleck plus a tint.</summary>
    public class BroomRideFleck : WorldFlightFleck
    {
        public Color color = Color.white;
    }

    /// <summary>The broom-riding half of a broom flight skyfaller, shared by the takeoff and the landing.</summary>
    internal class BroomRide
    {
        private static readonly BroomRideExtension Default = new BroomRideExtension();

        // Pawn render layers: the body is 0. Behind it, but in front of what vanilla puts at -10; in front, where
        // vanilla draws a carried weapon.
        private const float LayerBehindRider = -5f;
        private const float LayerBeforeRider = 90f;

        private readonly Skyfaller owner;
        private BroomRideExtension ext;
        private Pawn rider;
        private Rot4 facing = Rot4.East;

        public BroomRide(Skyfaller owner)
        {
            this.owner = owner;
        }

        public BroomRideExtension Ext => ext ??= owner.def.GetModExtension<BroomRideExtension>() ?? Default;

        public Pawn Rider => rider ??= FindRider(owner.innerContainer);

        /// <summary>+1 riding east, -1 riding west.</summary>
        private float Sign => facing == Rot4.West ? -1f : 1f;

        public void ExposeData()
        {
            Scribe_Values.Look(ref facing, "broomFacing", Rot4.East);
        }

        /// <summary>Turns the rider side-on, east or west, for the whole flight.</summary>
        public void Mount(bool east)
        {
            facing = east ? Rot4.East : Rot4.West;
            if (Rider != null)
            {
                Rider.Rotation = facing;
            }
        }

        /// <summary>Mirrors the curves' offset and lean for a rider facing west, and adds the hover bob.</summary>
        public void Adjust(float startX, ref Vector3 drawLoc, ref float extraRotation, float timeInAnimation)
        {
            drawLoc.x = startX + (drawLoc.x - startX) * Sign;
            extraRotation *= Sign;
            BroomRideExtension e = Ext;
            if (e.bobCurve != null && e.bobPeriodTicks > 0)
            {
                drawLoc.z += e.bobCurve.Evaluate(timeInAnimation) * Mathf.Sin(owner.ageTicks * (2f * Mathf.PI / e.bobPeriodTicks));
            }
        }

        /// <summary>The point on the ground under the rider.</summary>
        private Vector3 GroundPos(float timeInAnimation)
        {
            Vector3 pos = owner.Position.ToVector3Shifted();
            SimpleCurve x = owner.def.skyfaller.xPositionCurve;
            if (x != null)
            {
                pos.x += x.Evaluate(timeInAnimation) * Sign;
            }
            return pos;
        }

        public void DrawShadow(Material material, float timeInAnimation)
        {
            if (material == null)
            {
                return;
            }
            float height = owner.def.skyfaller.zPositionCurve?.Evaluate(timeInAnimation) ?? 0f;
            int ticks = Mathf.RoundToInt(Mathf.Max(0f, height) * Ext.shadowTicksPerCell);
            Skyfaller.DrawDropSpotShadow(GroundPos(timeInAnimation), Rot4.North, material, owner.def.skyfaller.shadowSize, ticks);
        }

        /// <summary>
        /// Draws the rider's own broom (their primary, so its style shows) under them at the weapon's own
        /// drawSize, as vanilla draws it aimed, leaned with the rider and shrunk only as the rider shrinks. A
        /// despawned pawn has no job, so vanilla never draws their weapon in flight.
        /// </summary>
        public void DrawBroom(Vector3 riderPos, float lean, float scale)
        {
            Thing broom = Rider?.equipment?.Primary;
            if (broom == null)
            {
                return;
            }
            BroomRideExtension e = Ext;
            float sign = Sign;
            Vector3 pos = riderPos + new Vector3(e.broomOffset.x * sign, 0f, e.broomOffset.z).RotatedBy(lean) * scale;
            pos.y += PawnRenderUtility.AltitudeForLayer(e.broomBehindRider ? LayerBehindRider : LayerBeforeRider);
            // The same mesh, angle, material and size vanilla uses to aim a weapon east or west
            // (PawnRenderUtility.DrawEquipmentAiming), so the muzzle points the way the rider faces like a broom handle.
            Graphic graphic = broom.Graphic;
            Material material = graphic is Graphic_StackCount stackCount
                ? stackCount.SubGraphicForStackCount(1, broom.def).MatSingleFor(broom)
                : graphic.MatSingleFor(broom);
            Mesh mesh = sign > 0f ? MeshPool.plane10 : MeshPool.plane10Flip;
            float angle = broom.def.equippedAngleOffset * sign + lean;
            Matrix4x4 matrix = Matrix4x4.TRS(pos, Quaternion.AngleAxis(angle, Vector3.up), new Vector3(graphic.drawSize.x * scale, 1f, graphic.drawSize.y * scale));
            Graphics.DrawMesh(mesh, matrix, material, 0);
        }

        public void Tick(Vector3 riderPos, float lean, float scale, float timeInAnimation)
        {
            List<BroomRideFleck> flecks = Ext.riderFlecks;
            Map map = owner.Map;
            if (flecks == null || map == null)
            {
                return;
            }
            float sign = Sign;
            for (int i = 0; i < flecks.Count; i++)
            {
                BroomRideFleck fleck = flecks[i];
                if (fleck?.fleckDef == null || !owner.IsHashIntervalTick(Mathf.Max(1, fleck.interval)) || !fleck.timeRange.Includes(timeInAnimation))
                {
                    continue;
                }
                Vector3 offset = new Vector3(fleck.offset.x * sign, 0f, fleck.offset.z);
                Vector3 pos;
                if (fleck.atGround)
                {
                    pos = GroundPos(timeInAnimation) + offset;
                }
                else
                {
                    pos = riderPos + offset.RotatedBy(lean) * scale;
                }
                for (int n = 0; n < fleck.count; n++)
                {
                    Throw(fleck, pos, map, sign, fleck.atGround ? 0f : lean, fleck.atGround ? 1f : scale);
                }
            }
        }

        public void Touchdown(Map map)
        {
            List<BroomRideFleck> flecks = Ext.touchdownFlecks;
            if (flecks == null || map == null)
            {
                return;
            }
            float sign = Sign;
            Vector3 ground = owner.Position.ToVector3Shifted();
            for (int i = 0; i < flecks.Count; i++)
            {
                BroomRideFleck fleck = flecks[i];
                if (fleck?.fleckDef == null)
                {
                    continue;
                }
                Vector3 pos = ground + new Vector3(fleck.offset.x * sign, 0f, fleck.offset.z);
                for (int n = 0; n < fleck.count; n++)
                {
                    Throw(fleck, pos, map, sign, 0f, 1f);
                }
            }
        }

        // Angles are clockwise from north, so mirroring east to west negates them.
        private static void Throw(BroomRideFleck fleck, Vector3 pos, Map map, float sign, float lean, float scale)
        {
            if (!pos.ShouldSpawnMotesAt(map))
            {
                return;
            }
            FleckCreationData data = FleckMaker.GetDataStatic(pos, map, fleck.fleckDef, fleck.scale.RandomInRange * scale);
            data.rotation = fleck.rotation.RandomInRange * sign + lean;
            data.rotationRate = fleck.rotationRate.RandomInRange * sign;
            data.velocityAngle = fleck.velocityAngle.RandomInRange * sign + lean;
            data.velocitySpeed = fleck.velocitySpeed.RandomInRange * scale;
            data.instanceColor = fleck.color;
            map.flecks.CreateFleck(data);
        }

        private static Pawn FindRider(ThingOwner container)
        {
            if (container == null)
            {
                return null;
            }
            for (int i = 0; i < container.Count; i++)
            {
                Thing thing = container[i];
                if (thing is Pawn pawn)
                {
                    return pawn;
                }
                if (thing is IActiveTransporter transporter && transporter.Contents != null)
                {
                    Pawn inner = FindRider(transporter.Contents.innerContainer);
                    if (inner != null)
                    {
                        return inner;
                    }
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Broom takeoff: the rider turns toward the destination's side of the world map (east or west), and
    /// flies the skyfaller's curves on their broom. See <see cref="BroomRideExtension"/>.
    /// </summary>
    public class BroomFlightLeaving : WorldFlightLeaving
    {
        private BroomRide ride;

        private BroomRide Ride => ride ??= new BroomRide(this);

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (!respawningAfterLoad)
            {
                Ride.Mount(TowardEast(map.Tile, destinationTile));
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Ride.ExposeData();
        }

        protected override void GetDrawPositionAndRotation(ref Vector3 drawLoc, out float extraRotation)
        {
            float startX = drawLoc.x;
            base.GetDrawPositionAndRotation(ref drawLoc, out extraRotation);
            Ride.Adjust(startX, ref drawLoc, ref extraRotation, TimeInAnimation);
        }

        protected override void DrawDropSpotShadow()
        {
            Ride.DrawShadow(ShadowMaterial, TimeInAnimation);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            base.DrawAt(drawLoc, flip);
            if (Ride.Rider != null)
            {
                RiderPose(drawLoc, out Vector3 pos, out float lean, out float scale);
                Ride.DrawBroom(pos, lean, scale);
            }
        }

        protected override void Tick()
        {
            if (Spawned && Ride.Rider != null)
            {
                RiderPose(DrawPos, out Vector3 pos, out float lean, out float scale);
                Ride.Tick(pos, lean, scale, TimeInAnimation);
            }
            base.Tick();
        }

        private void RiderPose(Vector3 drawLoc, out Vector3 pos, out float lean, out float scale)
        {
            pos = drawLoc;
            GetDrawPositionAndRotation(ref pos, out _);
            if (!TryGetPawnTransform(out lean, out scale))
            {
                lean = 0f;
                scale = 1f;
            }
        }

        // Vanilla lines a map up with the world map (coasts, rivers and caravan exits sit on the matching side),
        // so the map's east is the world's east.
        private static bool TowardEast(PlanetTile from, PlanetTile to)
        {
            if (from.Valid && to.Valid && from != to && from.Layer == to.Layer)
            {
                float heading = Find.WorldGrid.GetHeadingFromTo(from, to);
                if (heading > 1f && heading < 179f)
                {
                    return true;
                }
                if (heading > 181f && heading < 359f)
                {
                    return false;
                }
            }
            return Rand.Bool;
        }
    }

    /// <summary>
    /// Broom landing: the rider glides in from one side on their broom, flares to brake, and hops down. See
    /// <see cref="BroomRideExtension"/>.
    /// </summary>
    public class BroomFlightIncoming : WorldFlightIncoming
    {
        private BroomRide ride;

        private BroomRide Ride => ride ??= new BroomRide(this);

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (!respawningAfterLoad)
            {
                Ride.Mount(Rand.Bool);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Ride.ExposeData();
        }

        protected override void GetDrawPositionAndRotation(ref Vector3 drawLoc, out float extraRotation)
        {
            float startX = drawLoc.x;
            base.GetDrawPositionAndRotation(ref drawLoc, out extraRotation);
            Ride.Adjust(startX, ref drawLoc, ref extraRotation, TimeInAnimation);
        }

        protected override void DrawDropSpotShadow()
        {
            Ride.DrawShadow(ShadowMaterial, TimeInAnimation);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            base.DrawAt(drawLoc, flip);
            if (Ride.Rider != null)
            {
                RiderPose(drawLoc, out Vector3 pos, out float lean, out float scale);
                Ride.DrawBroom(pos, lean, scale);
            }
        }

        protected override void Tick()
        {
            if (Spawned && Ride.Rider != null)
            {
                RiderPose(DrawPos, out Vector3 pos, out float lean, out float scale);
                Ride.Tick(pos, lean, scale, TimeInAnimation);
            }
            base.Tick();
        }

        protected override void Impact()
        {
            Ride.Touchdown(Map);
            base.Impact();
        }

        private void RiderPose(Vector3 drawLoc, out Vector3 pos, out float lean, out float scale)
        {
            pos = drawLoc;
            GetDrawPositionAndRotation(ref pos, out _);
            if (!TryGetPawnTransform(out lean, out scale))
            {
                lean = 0f;
                scale = 1f;
            }
        }
    }
}
