using System;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    [DataContract]
    public sealed class RoofRamp
    {
        public const float Run = 4.2f;
        public const float Width = 1.35f;
        public const float Thickness = .09f;
        public const float FootClearance = .10f;
        private const float MaxGrade = .78f;

        [DataMember(IsRequired = true)] public string FoundationId { get; set; }
        [DataMember(IsRequired = true)] public FoundationEdge Edge { get; set; }
        [DataMember(IsRequired = true)] public float BottomY { get; set; }

        public WorldPosition Top(WorldPosition foundation)
        {
            var top = FoundationEdgePiece.OnEdge(foundation, Edge);
            var roof = FoundationEdgePiece.RoofBounds(foundation);
            top.Y = roof.Y + roof.Height * .5f;
            return top;
        }

        public WorldPosition Bottom(WorldPosition foundation)
        {
            var bottom = FoundationEdgePiece.OnEdge(foundation, Edge);
            var outward = FoundationEdgePiece.Axis(Edge);
            bottom.X += outward.X * Run;
            bottom.Z += outward.Z * Run;
            bottom.Y = BottomY;
            return bottom;
        }

        public bool CanReach(WorldPosition foundation) => Bottom(foundation).IsValid &&
            Math.Abs(BottomY - foundation.Y) <= .45f &&
            Top(foundation).Y > BottomY && Top(foundation).Y - BottomY <= MaxGrade * Run;

        public bool BlocksStanding(WorldPosition foundation, WorldPosition feet, float radius)
        {
            var top = Top(foundation);
            var direction = FoundationEdgePiece.Axis(Edge);
            float x = feet.X - top.X, z = feet.Z - top.Z;
            float along = x * direction.X + z * direction.Z;
            float across = x * direction.Z - z * direction.X;
            if (Math.Abs(across) > Width * .5f + radius || along < -radius || along > Run + radius)
                return false;
            if (Math.Abs(across) <= Width * .5f && along >= 0 && along <= Run &&
                feet.Y >= SurfaceY(top.Y, along) - .04f)
                return false;
            float near = Math.Max(0, along - radius);
            float far = Math.Min(Run, along + radius);
            float high = SurfaceY(top.Y, near);
            float low = SurfaceY(top.Y, far) - Thickness;
            return feet.Y + .15f < high && feet.Y + 1.8f > low;
        }

        public bool TrySurfaceHeight(WorldPosition foundation, float x, float z, out float height)
        {
            var top = Top(foundation);
            var direction = FoundationEdgePiece.Axis(Edge);
            x -= top.X;
            z -= top.Z;
            float along = x * direction.X + z * direction.Z;
            height = SurfaceY(top.Y, along);
            return along >= 0 && along <= Run && Math.Abs(x * direction.Z - z * direction.X) <= Width * .5f;
        }

        private float SurfaceY(float top, float along) => top + (BottomY - top) * along / Run;
    }
}
