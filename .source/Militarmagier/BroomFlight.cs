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
        /// How opaque the rider, their broom and their shadow are, 0 to 1, over TimeInAnimation: the takeoff
        /// fades out into the sky and the landing fades in from it. Null = always opaque.
        /// </summary>
        public SimpleCurve alphaCurve;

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

    /// <summary>FFF's flight fleck plus a tint, a scatter and the rider's fade.</summary>
    public class BroomRideFleck : WorldFlightFleck
    {
        /// <summary>Tint; its alpha works too.</summary>
        public Color color = Color.white;

        /// <summary>Scatter each fleck this far (cells) around its offset.</summary>
        public float spawnRadius;

        /// <summary>Fade with the rider (<see cref="BroomRideExtension.alphaCurve"/>). Not for atGround flecks.</summary>
        public bool fadeWithRider = true;
    }

    /// <summary>
    /// A skyfaller carrying a broom rider who fades in or out. <see cref="Patch_PawnRenderTree_Draw"/> looks
    /// for one up the rider's holder chain.
    /// </summary>
    internal interface IBroomRiderFade
    {
        /// <summary>0 = invisible, 1 = fully drawn.</summary>
        float RiderAlpha { get; }
    }

    /// <summary>See-through drawing for the broom flight's fade.</summary>
    internal static class BroomFade
    {
        private static readonly Dictionary<Material, Material> transparentMats = new Dictionary<Material, Material>();

        /// <summary>
        /// A copy of <paramref name="baseMat"/> on the transparent shader, so its colour's alpha shows: pawn and
        /// weapon materials are cutout, which ignores it. Main thread only, as it may create the material.
        /// </summary>
        public static Material Transparent(Material baseMat)
        {
            if (!transparentMats.TryGetValue(baseMat, out Material mat))
            {
                mat = new Material(baseMat)
                {
                    name = baseMat.name + "_BroomFade",
                    shader = ShaderDatabase.Transparent,
                };
                transparentMats.Add(baseMat, mat);
            }
            return mat;
        }

        /// <summary>The rider's opacity, for an unspawned pawn riding a broom flight; false for anyone else.</summary>
        public static bool TryGetRiderAlpha(Pawn pawn, out float alpha)
        {
            alpha = 1f;
            if (pawn == null || pawn.Spawned)
            {
                return false;
            }
            // Leaving: skyfaller > ActiveTransporter > its contents > pawn. Landing: the skyfaller holds it directly.
            IThingHolder holder = pawn.ParentHolder;
            for (int depth = 0; depth < 4 && holder != null; depth++)
            {
                if (holder is IBroomRiderFade fade)
                {
                    alpha = fade.RiderAlpha;
                    return true;
                }
                holder = holder.ParentHolder;
            }
            return false;
        }
    }

    /// <summary>The broom-riding half of a broom flight skyfaller, shared by the takeoff and the landing.</summary>
    [StaticConstructorOnStartup]
    internal class BroomRide
    {
        private static readonly BroomRideExtension Default = new BroomRideExtension();

        private static readonly MaterialPropertyBlock broomBlock = new MaterialPropertyBlock();
        private static readonly MaterialPropertyBlock shadowBlock = new MaterialPropertyBlock();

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

        public float Alpha(float timeInAnimation)
        {
            SimpleCurve curve = Ext.alphaCurve;
            return curve == null ? 1f : Mathf.Clamp01(curve.Evaluate(timeInAnimation));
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

        /// <summary>
        /// Vanilla's drop pod shadow (Skyfaller.DrawDropSpotShadow) under the rider: larger and fainter the
        /// higher they are, gone above 200 / <see cref="BroomRideExtension.shadowTicksPerCell"/> cells, and
        /// fading with the rider.
        /// </summary>
        public void DrawShadow(Material material, float timeInAnimation)
        {
            if (material == null)
            {
                return;
            }
            float height = owner.def.skyfaller.zPositionCurve?.Evaluate(timeInAnimation) ?? 0f;
            float ticks = Mathf.Max(0f, height) * Ext.shadowTicksPerCell;
            float alpha = Mathf.InverseLerp(200f, 150f, ticks) * Alpha(timeInAnimation);
            if (alpha <= 0f)
            {
                return;
            }
            Vector3 pos = GroundPos(timeInAnimation);
            pos.y = AltitudeLayer.Shadows.AltitudeFor();
            float size = 1f + ticks / 100f;
            Vector2 shadowSize = owner.def.skyfaller.shadowSize;
            Matrix4x4 matrix = Matrix4x4.TRS(pos, Quaternion.identity, new Vector3(size * shadowSize.x, 1f, size * shadowSize.y));
            shadowBlock.SetColor(ShaderPropertyIDs.Color, new Color(1f, 1f, 1f, alpha));
            Graphics.DrawMesh(MeshPool.plane10Back, matrix, material, 0, null, 0, shadowBlock);
        }

        /// <summary>
        /// Draws the rider's own broom (their primary, so its style shows) under them at the weapon's own
        /// drawSize, as vanilla draws it aimed, leaned and faded with the rider. A despawned pawn has no job,
        /// so vanilla never draws their weapon in flight.
        /// </summary>
        public void DrawBroom(Vector3 riderPos, float lean, float alpha)
        {
            Thing broom = Rider?.equipment?.Primary;
            if (broom == null || alpha <= 0f)
            {
                return;
            }
            BroomRideExtension e = Ext;
            float sign = Sign;
            Vector3 pos = riderPos + new Vector3(e.broomOffset.x * sign, 0f, e.broomOffset.z).RotatedBy(lean);
            pos.y += PawnRenderUtility.AltitudeForLayer(e.broomBehindRider ? LayerBehindRider : LayerBeforeRider);
            // The same mesh, angle, material and size vanilla uses to aim a weapon east or west
            // (PawnRenderUtility.DrawEquipmentAiming), so the muzzle points the way the rider faces like a broom handle.
            Graphic graphic = broom.Graphic;
            Material material = graphic is Graphic_StackCount stackCount
                ? stackCount.SubGraphicForStackCount(1, broom.def).MatSingleFor(broom)
                : graphic.MatSingleFor(broom);
            Mesh mesh = sign > 0f ? MeshPool.plane10 : MeshPool.plane10Flip;
            float angle = broom.def.equippedAngleOffset * sign + lean;
            Matrix4x4 matrix = Matrix4x4.TRS(pos, Quaternion.AngleAxis(angle, Vector3.up), new Vector3(graphic.drawSize.x, 1f, graphic.drawSize.y));
            if (alpha >= 1f)
            {
                Graphics.DrawMesh(mesh, matrix, material, 0);
                return;
            }
            Color color = material.color;
            color.a *= alpha;
            broomBlock.SetColor(ShaderPropertyIDs.Color, color);
            Graphics.DrawMesh(mesh, matrix, BroomFade.Transparent(material), 0, null, 0, broomBlock);
        }

        public void Tick(Vector3 riderPos, float lean, float timeInAnimation)
        {
            List<BroomRideFleck> flecks = Ext.riderFlecks;
            Map map = owner.Map;
            if (flecks == null || map == null)
            {
                return;
            }
            float sign = Sign;
            float alpha = Alpha(timeInAnimation);
            for (int i = 0; i < flecks.Count; i++)
            {
                BroomRideFleck fleck = flecks[i];
                if (fleck?.fleckDef == null || !owner.IsHashIntervalTick(Mathf.Max(1, fleck.interval)) || !fleck.timeRange.Includes(timeInAnimation))
                {
                    continue;
                }
                Vector3 offset = new Vector3(fleck.offset.x * sign, 0f, fleck.offset.z);
                if (fleck.atGround)
                {
                    Vector3 ground = GroundPos(timeInAnimation) + offset;
                    for (int n = 0; n < fleck.count; n++)
                    {
                        Throw(fleck, ground, map, sign, 0f, 1f);
                    }
                    continue;
                }
                float fleckAlpha = fleck.fadeWithRider ? alpha : 1f;
                if (fleckAlpha <= 0f)
                {
                    continue;
                }
                Vector3 pos = riderPos + offset.RotatedBy(lean);
                for (int n = 0; n < fleck.count; n++)
                {
                    Throw(fleck, pos, map, sign, lean, fleckAlpha);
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
        private static void Throw(BroomRideFleck fleck, Vector3 pos, Map map, float sign, float lean, float alpha)
        {
            if (fleck.spawnRadius > 0f)
            {
                pos += Rand.InsideUnitCircleVec3 * fleck.spawnRadius;
            }
            if (!pos.ShouldSpawnMotesAt(map))
            {
                return;
            }
            FleckCreationData data = FleckMaker.GetDataStatic(pos, map, fleck.fleckDef, fleck.scale.RandomInRange);
            data.rotation = fleck.rotation.RandomInRange * sign + lean;
            data.rotationRate = fleck.rotationRate.RandomInRange * sign;
            data.velocityAngle = fleck.velocityAngle.RandomInRange * sign + lean;
            data.velocitySpeed = fleck.velocitySpeed.RandomInRange;
            Color color = fleck.color;
            color.a *= alpha;
            data.instanceColor = color;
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
    /// Broom takeoff: the rider turns toward the destination's side of the world map (east or west), flies
    /// the skyfaller's curves on their broom and fades into the sky. See <see cref="BroomRideExtension"/>.
    /// </summary>
    public class BroomFlightLeaving : WorldFlightLeaving, IBroomRiderFade
    {
        private BroomRide ride;

        private BroomRide Ride => ride ??= new BroomRide(this);

        float IBroomRiderFade.RiderAlpha => Ride.Alpha(TimeInAnimation);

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
                RiderPose(drawLoc, out Vector3 pos, out float lean);
                Ride.DrawBroom(pos, lean, Ride.Alpha(TimeInAnimation));
            }
        }

        protected override void Tick()
        {
            if (Spawned && Ride.Rider != null)
            {
                RiderPose(DrawPos, out Vector3 pos, out float lean);
                Ride.Tick(pos, lean, TimeInAnimation);
            }
            base.Tick();
        }

        private void RiderPose(Vector3 drawLoc, out Vector3 pos, out float lean)
        {
            pos = drawLoc;
            GetDrawPositionAndRotation(ref pos, out _);
            if (!TryGetPawnTransform(out lean, out _))
            {
                lean = 0f;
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
    /// Broom landing: the rider fades in from the sky, glides in from one side on their broom, flares to
    /// brake, and hops down. See <see cref="BroomRideExtension"/>.
    /// </summary>
    public class BroomFlightIncoming : WorldFlightIncoming, IBroomRiderFade
    {
        private BroomRide ride;

        private BroomRide Ride => ride ??= new BroomRide(this);

        float IBroomRiderFade.RiderAlpha => Ride.Alpha(TimeInAnimation);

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
                RiderPose(drawLoc, out Vector3 pos, out float lean);
                Ride.DrawBroom(pos, lean, Ride.Alpha(TimeInAnimation));
            }
        }

        protected override void Tick()
        {
            if (Spawned && Ride.Rider != null)
            {
                RiderPose(DrawPos, out Vector3 pos, out float lean);
                Ride.Tick(pos, lean, TimeInAnimation);
            }
            base.Tick();
        }

        protected override void Impact()
        {
            Ride.Touchdown(Map);
            base.Impact();
        }

        private void RiderPose(Vector3 drawLoc, out Vector3 pos, out float lean)
        {
            pos = drawLoc;
            GetDrawPositionAndRotation(ref pos, out _);
            if (!TryGetPawnTransform(out lean, out _))
            {
                lean = 0f;
            }
        }
    }
}
