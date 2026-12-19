using System;
using System.Collections.Generic;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace RhinoSketchingTool
{
    public sealed partial class SketchController
    {
        sealed class Hit
        {
            public Point3d Point;
            public Vector3d Normal;
            public Guid ObjectId; // The placed object a comment can refer to. Empty for a plane.
            public Target Member;
            public Transform Placement;

            // Two hits on different pieces of one block must not bridge a gap. The same
            // definition member can also appear at several placements inside that block.
            public bool SameSurface(Hit other) => other != null && ObjectId == other.ObjectId &&
                Member == other.Member && Placement == other.Placement;
        }

        // A set of objects in one coordinate system. Each definition is read once per
        // pick/drag, even when a model contains thousands of copies of a nested block.
        sealed class SurfaceTargets
        {
            public Guid ViewportId;
            public readonly List<Target> Members = new List<Target>();
            public BoundingBox Bounds = BoundingBox.Empty;
        }

        sealed class BlockTarget : Target
        {
            public SurfaceTargets Definition;
            public Transform ToParent, FromParent;
        }

        class Target
        {
            public Guid Id;
            public RhinoObject Object;
            public BoundingBox Box;
            public Mesh[] Meshes;
            Brep brep;
            bool prepared;

            // Work in the original coordinates. Never transform Rhino's own geometry or
            // display meshes. Only prepare geometry the pointer actually passes over.
            public void Prepare()
            {
                if (prepared) return;
                prepared = true;
                GeometryBase geometry = Object.Geometry;
                if (geometry is Mesh mesh)
                {
                    Meshes = new[] { mesh };
                    return;
                }

                if (geometry is Brep b) brep = b;
                else if (geometry is Extrusion extrusion) brep = extrusion.ToBrep(true);
                else if (geometry is Surface surface) brep = surface.ToBrep();

                Meshes = Object.GetMeshes(MeshType.Render);
                if (Meshes != null && Meshes.Length > 0) return;
                // A definition or an object in wireframe may have no render cache.
                if (brep != null) Meshes = Mesh.CreateFromBrep(brep, MeshingParameters.FastRenderMesh);
                else if (geometry is SubD subd) Meshes = new[] { Mesh.CreateFromSubD(subd, 3) };
            }

            public Vector3d SurfaceNormal(Mesh mesh, ref Point3d point)
            {
                // Pull the display-mesh hit onto the actual face. At a Brep edge
                // ClosestPoint returns an edge tangent, which cannot orient a plane.
                if (brep != null && brep.ClosestPoint(point, out Point3d onFace, out ComponentIndex part,
                    out double _, out double _, Math.Max(Box.Diagonal.Length * 0.05, 1e-6), out Vector3d normal)
                    && part.ComponentIndexType == ComponentIndexType.BrepFace && normal.IsValid && !normal.IsTiny())
                {
                    point = onFace;
                    return normal;
                }

                int index = mesh.ClosestPoint(point, out Point3d _, out Vector3d n, 0);
                if (index < 0) return Vector3d.Unset;
                if (n.IsValid && !n.IsTiny()) return n;
                MeshFace face = mesh.Faces[index];
                Point3d a = mesh.Vertices.Point3dAt(face.A);
                return Vector3d.CrossProduct(mesh.Vertices.Point3dAt(face.B) - a, mesh.Vertices.Point3dAt(face.C) - a);
            }
        }

        static SurfaceTargets CollectTargets(RhinoDoc doc, RhinoViewport viewport)
        {
            const ObjectType types = ObjectType.Surface | ObjectType.Brep | ObjectType.Extrusion |
                ObjectType.Mesh | ObjectType.SubD | ObjectType.InstanceReference;
            Guid viewportId = viewport.Id;
            bool modelView = viewport.ViewportType == ViewportType.StandardModelingViewport;
            double tolerance = doc.ModelAbsoluteTolerance;
            var layers = new Dictionary<int, bool>();
            var definitions = new Dictionary<int, SurfaceTargets>();

            bool Shown(int index)
            {
                if (layers.TryGetValue(index, out bool shown)) return shown;
                if (index < 0 || index >= doc.Layers.Count) return false;
                Layer layer = doc.Layers[index];
                layers[index] = false; // also stops a malformed parent cycle
                if (layer == null || layer.IsDeleted || !layer.IsVisible || (modelView && !layer.ModelIsVisible)
                    || !layer.PerViewportIsVisible(viewportId)) return false;
                if (layer.ParentLayerId != Guid.Empty &&
                    !Shown(doc.Layers.Find(layer.ParentLayerId, true, RhinoMath.UnsetIntIndex))) return false;
                layers[index] = true;
                return true;
            }

            SurfaceTargets Collect(IEnumerable<RhinoObject> objects)
            {
                var set = new SurfaceTargets { ViewportId = viewportId };
                foreach (RhinoObject obj in objects)
                {
                    if (obj == null || obj.IsDeleted || (obj.ObjectType & types) == 0) continue;
                    ObjectAttributes attributes = obj.Attributes;
                    if (!attributes.Visible || attributes.HasHideInDetailOverrideSet(viewportId) || !Shown(attributes.LayerIndex)) continue;

                    Target target;
                    if (obj is InstanceObject instance)
                    {
                        InstanceDefinition definition = instance.InstanceDefinition;
                        Transform placement = instance.InstanceXform;
                        if (definition == null || definition.IsDeleted || !placement.IsAffine ||
                            !placement.TryGetInverse(out Transform inverse)) continue;
                        if (!definitions.TryGetValue(definition.Index, out SurfaceTargets members))
                        {
                            // Null while visiting this definition prevents circular links.
                            definitions[definition.Index] = null;
                            members = Collect(definition.GetObjects());
                            definitions[definition.Index] = members;
                        }
                        if (members == null || !members.Bounds.IsValid) continue;
                        BoundingBox bounds = members.Bounds;
                        bounds.Transform(placement);
                        if (!bounds.IsValid) continue;
                        target = new BlockTarget { Id = obj.Id, Box = bounds, Definition = members,
                            ToParent = placement, FromParent = inverse };
                    }
                    else
                    {
                        GeometryBase geometry = obj.Geometry;
                        if (geometry == null) continue;
                        BoundingBox bounds = geometry.GetBoundingBox(false);
                        if (!bounds.IsValid) continue;
                        // Flat surfaces need a little thickness for the ray/box test.
                        bounds.Inflate(Math.Max(bounds.Diagonal.Length * 1e-4, tolerance));
                        target = new Target { Id = obj.Id, Box = bounds, Object = obj };
                    }
                    set.Bounds.Union(target.Box);
                    set.Members.Add(target);
                }
                return set;
            }

            // Rhino groups are memberships on ordinary objects. Enumerate them once,
            // even if several groups overlap. Only a placed instance opens a definition.
            return Collect(doc.Objects.GetObjectList(new ObjectEnumeratorSettings
            {
                ObjectTypeFilter = types, ActiveObjects = true, ReferenceObjects = true,
                NormalObjects = true, LockedObjects = true, IdefObjects = false,
                HiddenObjects = false, DeletedObjects = false, VisibleFilter = true, ViewportFilter = viewport,
            }));
        }

        // Comments, Pick a face, Place cursor and Draw on Object all use the same ray.
        static Hit HitSurface(RhinoViewport viewport, Line line, SurfaceTargets targets)
        {
            var hit = new Hit();
            Mesh winningMesh = null;
            Vector3d forward = line.Direction;
            if (!forward.Unitize()) return null;
            double nearest = double.PositiveInfinity;

            void Visit(SurfaceTargets set, Line local, Transform toWorld, Guid owner)
            {
                Vector3d direction = local.Direction;
                if (!direction.Unitize()) return;
                var ray = new Ray3d(local.From, direction);
                foreach (Target target in set.Members)
                {
                    if (!Intersection.LineBox(local, target.Box, 0, out Interval _)) continue;
                    if (target is BlockTarget block)
                    {
                        Line childLine = local;
                        childLine.Transform(block.FromParent);
                        Visit(block.Definition, childLine, toWorld * block.ToParent, owner == Guid.Empty ? block.Id : owner);
                        continue;
                    }
                    target.Prepare();
                    if (target.Meshes == null) continue;
                    foreach (Mesh mesh in target.Meshes)
                    {
                        if (mesh == null) continue;
                        double t = Intersection.MeshRay(mesh, ray);
                        if (t < 0) continue;
                        Point3d point = ray.PointAt(t);
                        // Local ray distances differ in scaled instances. Compare all
                        // candidates along the original viewport ray in model units.
                        double depth = (toWorld * point - line.From) * forward;
                        if (!(depth >= 0 && depth < nearest)) continue;
                        nearest = depth;
                        hit.Point = point;
                        hit.ObjectId = owner == Guid.Empty ? target.Id : owner;
                        hit.Member = target;
                        hit.Placement = toWorld;
                        winningMesh = mesh;
                    }
                }
            }

            Visit(targets, line, Transform.Identity, Guid.Empty);
            if (winningMesh == null || !hit.Placement.TryGetInverse(out Transform inverse)) return null;
            Vector3d normal = hit.Member.SurfaceNormal(winningMesh, ref hit.Point);
            hit.Point = hit.Placement * hit.Point;
            // The inverse transpose keeps the normal perpendicular under uneven scale,
            // shearing and reflections. The picking tool turns it toward the viewer.
            if (normal.IsValid) normal = inverse.Transpose() * normal;
            if (!normal.IsValid || !normal.Unitize())
            {
                normal = -viewport.CameraDirection;
                normal.Unitize();
            }
            hit.Normal = normal;
            return hit;
        }
    }
}
