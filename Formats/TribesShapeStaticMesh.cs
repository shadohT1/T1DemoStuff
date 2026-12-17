using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo(
    "ArenaPrototype.MapCompatibility.Tribes.Formats.Tests")]
[assembly: InternalsVisibleTo("ArenaPrototype.Tests.EditMode")]

namespace ArenaPrototype.MapCompatibility.Tribes.Formats
{
    public readonly struct TribesShapeStaticVertex
    {
        internal TribesShapeStaticVertex(
            TribesFloat3 position,
            TribesFloat2 textureCoordinate,
            TribesFloat3 normal,
            byte normalIndex)
        {
            Position = position;
            TextureCoordinate = textureCoordinate;
            Normal = normal;
            NormalIndex = normalIndex;
        }

        public TribesFloat3 Position { get; }
        public TribesFloat2 TextureCoordinate { get; }
        public TribesFloat3 Normal { get; }
        public byte NormalIndex { get; }
    }

    public struct TribesShapeStaticNodePose
    {
        internal TribesShapeStaticNodePose(
            TribesFloat3 position,
            TribesFloat3 axisX,
            TribesFloat3 axisY,
            TribesFloat3 axisZ)
        {
            Position = position;
            AxisX = axisX;
            AxisY = axisY;
            AxisZ = axisZ;
        }

        public TribesFloat3 Position { get; }
        public TribesFloat3 AxisX { get; }
        public TribesFloat3 AxisY { get; }
        public TribesFloat3 AxisZ { get; }
    }

    public struct TribesShapeStaticSequenceSample
    {
        public TribesShapeStaticSequenceSample(
            int sequenceIndex, float normalizedPosition)
        {
            SequenceIndex = sequenceIndex;
            NormalizedPosition = normalizedPosition;
        }

        public int SequenceIndex { get; }
        public float NormalizedPosition { get; }
    }

    public readonly struct TribesShapeStaticTriangle
    {
        internal TribesShapeStaticTriangle(
            int objectIndex,
            int meshIndex,
            int materialIndex,
            in TribesShapeStaticVertex vertex0,
            in TribesShapeStaticVertex vertex1,
            in TribesShapeStaticVertex vertex2)
        {
            ObjectIndex = objectIndex;
            MeshIndex = meshIndex;
            MaterialIndex = materialIndex;
            Vertex0 = vertex0;
            Vertex1 = vertex1;
            Vertex2 = vertex2;
        }

        public int ObjectIndex { get; }
        public int MeshIndex { get; }
        public int MaterialIndex { get; }
        public TribesShapeStaticVertex Vertex0 { get; }
        public TribesShapeStaticVertex Vertex1 { get; }
        public TribesShapeStaticVertex Vertex2 { get; }
    }

    public sealed class TribesShapeStaticMesh
    {
        internal TribesShapeStaticMesh(
            TribesShapeStaticTriangle[] triangles)
        {
            Triangles = new ReadOnlyCollection<TribesShapeStaticTriangle>(
                (TribesShapeStaticTriangle[])triangles.Clone());
        }

        public IReadOnlyList<TribesShapeStaticTriangle> Triangles { get; }
    }

    // Default-pose traversal and face order are adapted from the pinned MIT
    // open-siege/siege-studio renderer recorded in THIRD-PARTY-NOTICES.md.
    // The decoded object offset is applied as a node-relative translation,
    // matching the pinned behavior oracle recorded in the provenance matrix.
    // The result deliberately remains in DarkStar file space.
    public static class TribesShapeStaticMeshBuilder
    {
        // Success carries only immutable empty fields; do not allocate one per animation track.
        private static readonly TribesDiagnostic Success = new TribesDiagnostic(TribesDiagnosticCode.None);
        private const short DefaultInvisibleFlag = 1;
        private const uint V7VisibleFlag = 0x80000000u;
        private const uint V7VisibilityMattersFlag = 0x40000000u;
        private const uint V7MaterialMattersFlag = 0x20000000u;
        private const uint V7FrameMattersFlag = 0x10000000u;
        private const uint V7MaterialIndexMask = 0x0fffffffu;
        private const uint V8VisibleFlag = 0x8000u;
        private const uint V8VisibilityMattersFlag = 0x4000u;
        private const uint V8MaterialMattersFlag = 0x2000u;
        private const uint V8FrameMattersFlag = 0x1000u;
        private const uint V8MaterialIndexMask = 0x0fffu;
        private const byte TrackedDefaultVisibility = 1;
        private const byte TrackedHidden = 2;
        private const byte TrackedVisible = 3;
        private const int WorkingBytesPerNode = 64;
        private const int WorkingBytesPerObjectSample = 16;
        private const int WorkingBytesPerSequenceSample = 16;
        private const int OutputBytesPerTriangle = 256;

        private struct ObjectSample
        {
            internal byte Visibility;
            internal int FrameIndex;
            internal int TextureFrameIndex;
        }

        // One entry per node over immutable decoded transforms: the local matrix, exact
        // interpolation key and the key pair's decoded data (~170 bytes, within the
        // sampler's 8 x WorkingBytesPerNode per node).
        private struct RetainedNodeInterpolation
        {
            internal Matrix Local;
            internal uint Previous, Next;
            internal int InterpolationBits;
            internal bool Valid;
            internal KeyPair Pair;
        }

        public static bool TryFilterObjects(
            TribesShapeStaticMesh source,
            ISet<int> objectIndices,
            out TribesShapeStaticMesh filtered,
            out TribesDiagnostic diagnostic)
        {
            filtered = null;
            if (source?.Triangles == null || objectIndices == null ||
                objectIndices.Count == 0)
                return Fail(
                    string.Empty,
                    "shapeStaticMesh.objectFilter",
                    "source mesh and nonempty object-index set",
                    source == null ? "missing source" : "missing objects",
                    out diagnostic,
                    TribesDiagnosticCode.InvalidArgument);

            foreach (int objectIndex in objectIndices)
                if (objectIndex < 0)
                    return Fail(
                        string.Empty,
                        "shapeStaticMesh.objectFilter",
                        "nonnegative object indices",
                        objectIndex.ToString(CultureInfo.InvariantCulture),
                        out diagnostic,
                        TribesDiagnosticCode.InvalidArgument);

            var triangles = new List<TribesShapeStaticTriangle>();
            foreach (TribesShapeStaticTriangle triangle in source.Triangles)
                if (objectIndices.Contains(triangle.ObjectIndex))
                    triangles.Add(triangle);
            if (triangles.Count == 0)
                return Fail(
                    string.Empty,
                    "shapeStaticMesh.objectFilter",
                    "at least one selected source triangle",
                    "none",
                    out diagnostic,
                    TribesDiagnosticCode.InvalidArgument);

            filtered = new TribesShapeStaticMesh(triangles.ToArray());
            diagnostic = Success;
            return true;
        }

        private struct Matrix
        {
            internal float M00;
            internal float M01;
            internal float M02;
            internal float M10;
            internal float M11;
            internal float M12;
            internal float M20;
            internal float M21;
            internal float M22;
            internal float X;
            internal float Y;
            internal float Z;

            internal static Matrix Identity => new Matrix
            {
                M00 = 1f,
                M11 = 1f,
                M22 = 1f,
            };
        }

        // Held shapes sample continuously, retaining buffers and decoded sequence
        // plans. The ordinary one-shot builders keep their existing behavior.
        public sealed class PositionSampler
        {
            private readonly TribesShapePlan _plan, _posePlan;
            private readonly TribesShapeSequencePlan[] _sequences;
            private readonly Matrix?[] _locals, _nodeLayer;
            private readonly Matrix[] _worlds, _defaultLocals;
            private readonly RetainedNodeInterpolation[] _nodeInterpolations;
            private readonly Dictionary<string, int> _nodeIndices = new(StringComparer.OrdinalIgnoreCase);
            private readonly bool[] _included, _selected;
            private readonly ObjectSample[] _objects, _objectLayer;
            private readonly TribesShapeStaticVertex[] _vertices;
            private readonly bool[] _vertexSampled;
            private readonly Matrix _rootDelta;
            private readonly bool _collisionOnly;
            private readonly TribesShapeStaticSequenceSample[] _collisionInputs;
            private int _collisionInputCount, _collisionPlayerViewNode;
            private bool _collisionPoseValid, _collisionRootIdentity, _collisionRenderRootDelta;
            private struct RetainedObject
            {
                internal Matrix World;
                internal int Frame, TextureOffset;
                internal bool Valid, Visible;
            }
            private readonly RetainedObject[] _retainedObjects;
            public TribesShapeStaticTriangle[] Triangles { get; }
            // Half-open output ranges changed by the last successful sample.
            // Node/material time still advances when both mesh ranges are empty.
            public int GeometryStart { get; private set; }
            public int GeometryEnd { get; private set; }
            public int TextureStart { get; private set; }
            public int TextureEnd { get; private set; }

            private PositionSampler(TribesShapePlan plan, TribesShapeSequencePlan[] sequences, int triangles, int vertices,
                bool collisionOnly = false)
            {
                _plan = plan;
                _collisionOnly = collisionOnly;
                _collisionInputs = collisionOnly ? new TribesShapeStaticSequenceSample[sequences.Length] : null;
                _posePlan = TribesShapePlanBuilder.CreateNodePosePlan(plan.Shape);
                _sequences = sequences;
                int nodes = plan.Shape.Nodes.Count, objects = plan.Shape.Objects.Count;
                _locals = new Matrix?[nodes]; _nodeLayer = new Matrix?[nodes];
                _nodeInterpolations = new RetainedNodeInterpolation[nodes];
                _worlds = new Matrix[nodes]; _included = new bool[nodes]; _selected = new bool[nodes];
                _objects = new ObjectSample[objects]; _objectLayer = new ObjectSample[objects];
                _retainedObjects = new RetainedObject[objects];
                _vertices = new TribesShapeStaticVertex[vertices]; _vertexSampled = new bool[vertices];
                _defaultLocals = new Matrix[nodes];
                for (int index = 0; index < nodes; index++)
                    _defaultLocals[index] = LocalTransform(plan.Shape, plan.Shape.Nodes[index], -1);
                _rootDelta = _defaultLocals[0];
                Triangles = new TribesShapeStaticTriangle[triangles];
                _parents = new int[nodes];
                for (int index = 0; index < nodes; index++) _parents[index] = plan.Shape.Nodes[index].ParentNodeIndex;
                _detailNodes = new int[plan.Detail.NodeIndices.Count];
                for (int index = 0; index < _detailNodes.Length; index++) _detailNodes[index] = plan.Detail.NodeIndices[index];
                _poseNodes = new int[_posePlan.Detail.NodeIndices.Count];
                for (int index = 0; index < _poseNodes.Length; index++) _poseNodes[index] = _posePlan.Detail.NodeIndices[index];
            }

            private readonly int[] _parents, _detailNodes, _poseNodes;

            // BuildWorldTransforms for this sampler's buffers without interface reads: same operations in the
            // same order. Its node and object checks depend only on the plans; TryCreate runs them once.
            private void BuildWorlds(int[] order, int playerViewNode, float? serverViewHeight = null)
            {
                Array.Clear(_included, 0, _included.Length);
                for (int ordinal = 0; ordinal < order.Length; ordinal++)
                {
                    int node = order[ordinal];
                    bool sampled = _locals[node].HasValue;
                    int parentIndex = _parents[node];
                    if (parentIndex >= 0 && _included[parentIndex])
                    {
                        if (node == playerViewNode && sampled)
                        {
                            // TS::NodeInstance::animateThis override1 (see BuildWorldTransforms).
                            ref readonly Matrix parent = ref _worlds[parentIndex];
                            var view = new Matrix { M01 = -1f, M10 = 1f, M22 = 1f, X = parent.X, Y = parent.Y, Z = parent.Z };
                            if (serverViewHeight.HasValue)
                            { view.X = view.Y = 0f; view.Z = serverViewHeight.Value; }
                            _worlds[node] = Multiply(view, _locals[node].GetValueOrDefault());
                        }
                        else if (sampled) _worlds[node] = Multiply(_worlds[parentIndex], _locals[node].GetValueOrDefault());
                        else _worlds[node] = Multiply(_worlds[parentIndex], _defaultLocals[node]);
                    }
                    else _worlds[node] = sampled ? _locals[node].GetValueOrDefault() : _defaultLocals[node];
                    _included[node] = true;
                }
            }

            public static bool TryCreate(TribesShapePlan plan, out PositionSampler sampler,
                out TribesDiagnostic diagnostic, TribesReadLimits limits = null)
                => TryCreate(plan, out sampler, out diagnostic, limits, nodesOnly: false);

            public static bool TryCreateForNodePoses(TribesShapePlan plan, out PositionSampler sampler,
                out TribesDiagnostic diagnostic, TribesReadLimits limits = null)
                => TryCreate(plan?.Shape == null ? null : TribesShapePlanBuilder.CreateNodePosePlan(plan.Shape),
                    out sampler, out diagnostic, limits, nodesOnly: true);

            // Retain collision-detail object tracks and all node ancestry, without
            // allocating or updating flattened render triangles during collision sampling.
            public static bool TryCreateForCollision(TribesShapePlan plan, out PositionSampler sampler,
                out TribesDiagnostic diagnostic, TribesReadLimits limits = null)
                => TryCreate(plan, out sampler, out diagnostic, limits, nodesOnly: true, collisionOnly: true);

            private static bool TryCreate(TribesShapePlan plan, out PositionSampler sampler,
                out TribesDiagnostic diagnostic, TribesReadLimits limits, bool nodesOnly, bool collisionOnly = false)
            {
                sampler = null;
                limits = limits ?? TribesReadLimits.Default;
                if (plan?.Shape == null || plan.Detail == null || plan.Shape.Nodes.Count == 0 ||
                    !TryBuild(plan, out _, out diagnostic, limits))
                    return Fail(plan?.Shape?.LogicalPath, "shapePositionSampler", "validated detail plan",
                        "invalid", out diagnostic);
                var nodes = new int[plan.Shape.Nodes.Count];
                for (int i = 0; i < nodes.Length; i++) nodes[i] = i;
                var objects = new int[plan.Detail.ObjectIndices.Count];
                for (int i = 0; i < objects.Length; i++) objects[i] = plan.Detail.ObjectIndices[i];
                // Always-node muzzle tracks and selected-detail object tracks share
                // the same native thread ordering, but not the render-root delta.
                var animationPlan = new TribesShapePlan(plan.Shape,
                    new TribesShapeDetailPlan(plan.Detail.DetailIndex, 0, nodes, objects));
                if (!TribesShapeSequencePlanBuilder.TryBuildAll(animationPlan, out var sequences, out diagnostic, limits))
                    return false;
                long count = 0;
                int vertices = 0;
                foreach (int index in plan.Detail.ObjectIndices)
                {
                    int mesh = plan.Shape.Objects[index].MeshIndex;
                    if (mesh < 0) continue;
                    TribesShapeMeshBlock source = plan.Shape.Meshes[mesh];
                    count += source.Faces.Count;
                    vertices = Math.Max(vertices, source.VerticesPerFrame == 0
                        ? source.Vertices.Count : source.VerticesPerFrame);
                }
                long bytes = count * OutputBytesPerTriangle +
                    (long)vertices * 40 +
                    // Include retained defaults, name lookup and one local interpolation per node.
                    (long)plan.Shape.Nodes.Count * WorkingBytesPerNode * 8 +
                    (long)plan.Shape.Objects.Count * (WorkingBytesPerObjectSample * 2 + 64) +
                    (collisionOnly ? (long)sequences.Length * 8 : 0);
                if ((!nodesOnly && count <= 0) || count > int.MaxValue || bytes > limits.MaximumInputBytes)
                    return Fail(plan.Shape.LogicalPath, "shapePositionSampler", "bounded nonempty geometry",
                        Number(count), out diagnostic, TribesDiagnosticCode.InputTooLarge);
                // The detail node/object checks a render sample's BuildWorlds relies on (plan-only).
                if (!collisionOnly && count > 0 && BuildWorldTransforms(plan.Shape, plan.Detail, null, null, out diagnostic) == null)
                    return false;
                sampler = new PositionSampler(plan, sequences, collisionOnly ? 0 : (int)count,
                    collisionOnly ? 0 : vertices, collisionOnly);
                return sampler.Sample(Array.Empty<TribesShapeStaticSequenceSample>(), false, out diagnostic,
                    rootNodeIdentity: collisionOnly);
            }

            // ---- Rigid pose output (GPU posing) ----------------------------------------------------------
            // Every drawn part of a rigid shape is one mesh frame and one texture frame moved by its object
            // transform, so a renderer can pose the Triangles corners from per-part matrices instead of
            // rewriting them. Parts are the detail objects with a mesh, in Triangles order.
            private int[] _rigidParts;
            /// <summary>True when every drawn part has at most one vertex frame and one texture frame.</summary>
            public bool SupportsRigidPose => RigidParts() != null;
            /// <summary>Per part: rows [M00 M01 M02 X][M10 M11 M12 Y][M20 M21 M22 Z] of the last SampleRigid.</summary>
            public float[] RigidWorlds { get; private set; }
            /// <summary>Per part: normal cofactor rows with the inverse determinant in row 0 w; zero for a hidden part.</summary>
            public float[] RigidNormals { get; private set; }
            /// <summary>Per part: drawn by the last SampleRigid (hidden parts collapse to the origin, as Sample writes them).</summary>
            public bool[] RigidVisible { get; private set; }
            public int RigidPartCount => RigidParts()?.Length ?? 0;
            /// <summary>The node a part hangs from and its offset there.</summary>
            public (int Node, TribesFloat3 Offset) RigidPartMount(int part)
            {
                var obj = _plan.Shape.Objects[RigidParts()[part]];
                return (obj.NodeIndex, obj.Offset);
            }
            public int NodeParent(int node) => _parents[node];
            /// <summary>A node's transform in its parent, as 3x4 rows: its default, or (sampled) as the last SampleRigid's
            /// sequences set it, null when none of them moves the node.</summary>
            public float[] NodeLocal(int node, bool sampled)
            {
                if (sampled && !_locals[node].HasValue) return null;
                Matrix m = sampled ? _locals[node].GetValueOrDefault() : _defaultLocals[node];
                return new[] { m.M00, m.M01, m.M02, m.X, m.M10, m.M11, m.M12, m.Y, m.M20, m.M21, m.M22, m.Z };
            }

            private int[] RigidParts(bool allowMultiFrame = false)
            {
                if (_rigidParts != null && !allowMultiFrame) return _rigidParts.Length == 0 && Triangles.Length > 0 ? null : _rigidParts;
                if (_rigidParts != null && _rigidParts.Length > 0) return _rigidParts;
                var parts = new List<int>();
                foreach (int objectIndex in _plan.Detail.ObjectIndices)
                {
                    var obj = _plan.Shape.Objects[objectIndex];
                    if (obj.MeshIndex < 0) continue;
                    var mesh = _plan.Shape.Meshes[obj.MeshIndex];
                    int textureFrames = mesh.TextureVerticesPerFrame > 0 ? mesh.TextureVertices.Count / mesh.TextureVerticesPerFrame : 1;
                    if (!allowMultiFrame && (mesh.Frames.Count > 1 || textureFrames > 1)) { _rigidParts = Array.Empty<int>(); return null; }
                    parts.Add(objectIndex);
                }
                _rigidParts = parts.ToArray();
                RigidWorlds = new float[_rigidParts.Length * 12];
                RigidNormals = new float[_rigidParts.Length * 12];
                RigidVisible = new bool[_rigidParts.Length];
                return _rigidParts;
            }

            /// <summary>Allows rigid node/bone sampling using frame 0 even when a part also carries cel/texture frames (e.g. plasma.dts, repairgun.dts).</summary>
            public bool EnableRigidPose(bool allowMultiFrame = true) => RigidParts(allowMultiFrame) != null && _rigidParts.Length > 0;

            /// <summary>
            /// The bind data for every Triangles corner, in Sample's corner order (face vertex 2, 1, 0):
            /// its part, its expanded part-space position and its decoded (unnormalized) normal.
            /// </summary>
            public void GetRigidBindCorners(out int[] parts, out float[] positions, out float[] normals)
            {
                if (RigidParts() == null) throw new InvalidOperationException("Shape is not rigid.");
                int corners = Triangles.Length * 3;
                parts = new int[corners]; positions = new float[corners * 3]; normals = new float[corners * 3];
                int corner = 0;
                for (int part = 0; part < _rigidParts.Length; part++)
                {
                    var source = _plan.Shape.Meshes[_plan.Shape.Objects[_rigidParts[part]].MeshIndex];
                    int firstVertex = source.Frames.Count == 0 ? 0 : source.Frames[0].FirstVertex;
                    TribesFloat3 scale = source.Frames.Count == 0
                        ? (source.HasMeshScale ? source.MeshScale : new TribesFloat3(1, 1, 1)) : source.Frames[0].Scale;
                    TribesFloat3 origin = source.Frames.Count == 0
                        ? (source.HasMeshScale ? source.MeshOrigin : default) : source.Frames[0].Origin;
                    for (int faceIndex = 0; faceIndex < source.Faces.Count; faceIndex++)
                    {
                        var face = source.Faces[faceIndex];
                        foreach (int vertexIndex in new[] { face.Vertex2, face.Vertex1, face.Vertex0 })
                        {
                            var packed = source.Vertices[checked(firstVertex + vertexIndex)];
                            var position = TribesShapeMeshBlock.ExpandPosition(packed, scale, origin);
                            var normal = TribesEncodedNormalV1.Decode(packed.NormalIndex);
                            parts[corner] = part;
                            positions[corner * 3] = position.X; positions[corner * 3 + 1] = position.Y; positions[corner * 3 + 2] = position.Z;
                            normals[corner * 3] = normal.X; normals[corner * 3 + 1] = normal.Y; normals[corner * 3 + 2] = normal.Z;
                            corner++;
                        }
                    }
                }
                if (corner != corners) throw new InvalidOperationException("Rigid corners differ from the sampled triangles.");
            }

            /// <summary>
            /// Sample's node, object and pose work without rewriting Triangles: fills RigidWorlds,
            /// RigidNormals and RigidVisible. Node poses (TryGetNodePose) update exactly as Sample's do.
            /// </summary>
            public bool SampleRigid(IReadOnlyList<TribesShapeStaticSequenceSample> samples,
                bool includeRenderRootDelta, out TribesDiagnostic diagnostic, bool rootNodeIdentity = false,
                int playerViewNode = -1, float? viewHeight = null)
            {
                if (RigidParts() == null || Triangles.Length == 0 || _collisionOnly)
                    return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.rigid", "rigid render sampler", "unsupported", out diagnostic);
                if (playerViewNode < -1 || playerViewNode >= _plan.Shape.Nodes.Count)
                    return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.playerViewNode", "valid node or -1",
                        Number(playerViewNode), out diagnostic);
                if (samples == null || samples.Count > _sequences.Length)
                    return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.samples", "bounded samples",
                        "invalid", out diagnostic);
                for (int i = 0; i < samples.Count; i++)
                {
                    var sample = samples[i];
                    if (sample.SequenceIndex < 0 || sample.SequenceIndex >= _sequences.Length ||
                        !Finite(sample.NormalizedPosition) || sample.NormalizedPosition < 0f || sample.NormalizedPosition > 1f)
                        return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.sample", "valid sequence and [0,1] position",
                            "invalid", out diagnostic);
                    for (int j = 0; j < i; j++)
                        if (samples[j].SequenceIndex == sample.SequenceIndex)
                            return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.sample", "unique sequences",
                                "duplicate", out diagnostic);
                }
                // Triangles are no longer this pose: the next CPU Sample rewrites every object.
                Array.Clear(_retainedObjects, 0, _retainedObjects.Length);
                GeometryStart = TextureStart = Triangles.Length;
                GeometryEnd = TextureEnd = 0;
                TribesShape shape = _plan.Shape;
                if (BuildCompositeNodeTransformSamples(shape, _sequences, samples, out diagnostic,
                        _locals, _nodeLayer, _selected, _nodeInterpolations) == null) return false;
                if (rootNodeIdentity) _locals[0] = Matrix.Identity;
                if (BuildCompositeObjectPositionSamples(shape, _sequences, samples, out diagnostic,
                        _objects, _objectLayer) == null) return false;
                BuildWorlds(_detailNodes, playerViewNode, viewHeight);
                for (int part = 0; part < _rigidParts.Length; part++)
                {
                    int objectIndex = _rigidParts[part];
                    TribesShapeObject obj = shape.Objects[objectIndex];
                    Matrix world = ApplyObjectOffset(_worlds[obj.NodeIndex], obj.Offset);
                    if (includeRenderRootDelta) world = Multiply(_rootDelta, world);
                    bool visible = IsVisible(obj, _objects, objectIndex) && shape.Meshes[obj.MeshIndex].Faces.Count > 0;
                    RigidVisible[part] = visible;
                    int w = part * 12;
                    RigidWorlds[w] = world.M00; RigidWorlds[w + 1] = world.M01; RigidWorlds[w + 2] = world.M02; RigidWorlds[w + 3] = world.X;
                    RigidWorlds[w + 4] = world.M10; RigidWorlds[w + 5] = world.M11; RigidWorlds[w + 6] = world.M12; RigidWorlds[w + 7] = world.Y;
                    RigidWorlds[w + 8] = world.M20; RigidWorlds[w + 9] = world.M21; RigidWorlds[w + 10] = world.M22; RigidWorlds[w + 11] = world.Z;
                    if (visible)
                    {
                        BuildNormalTransform(world, out var c, out float inverse);
                        RigidNormals[w] = c.M00; RigidNormals[w + 1] = c.M01; RigidNormals[w + 2] = c.M02; RigidNormals[w + 3] = inverse;
                        RigidNormals[w + 4] = c.M10; RigidNormals[w + 5] = c.M11; RigidNormals[w + 6] = c.M12; RigidNormals[w + 7] = 0;
                        RigidNormals[w + 8] = c.M20; RigidNormals[w + 9] = c.M21; RigidNormals[w + 10] = c.M22; RigidNormals[w + 11] = 0;
                    }
                    else Array.Clear(RigidNormals, w, 12);
                }
                // Named image/muzzle transforms exclude the render delta and keep full ancestry.
                BuildWorlds(_poseNodes, playerViewNode, viewHeight);
                diagnostic = Success;
                return true;
            }

            public bool Sample(IReadOnlyList<TribesShapeStaticSequenceSample> samples,
                bool includeRenderRootDelta, out TribesDiagnostic diagnostic, bool rootNodeIdentity = false,
                int playerViewNode = -1)
            {
                if (playerViewNode < -1 || playerViewNode >= _plan.Shape.Nodes.Count)
                    return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.playerViewNode", "valid node or -1",
                        Number(playerViewNode), out diagnostic);
                if (samples == null || samples.Count > _sequences.Length)
                    return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.samples", "bounded samples",
                        "invalid", out diagnostic);
                for (int i = 0; i < samples.Count; i++)
                {
                    var sample = samples[i];
                    if (sample.SequenceIndex < 0 || sample.SequenceIndex >= _sequences.Length ||
                        !Finite(sample.NormalizedPosition) || sample.NormalizedPosition < 0f || sample.NormalizedPosition > 1f)
                        return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.sample", "valid sequence and [0,1] position",
                            "invalid", out diagnostic);
                    for (int j = 0; j < i; j++)
                        if (samples[j].SequenceIndex == sample.SequenceIndex)
                            return Fail(_plan.Shape.LogicalPath, "shapePositionSampler.sample", "unique sequences",
                                "duplicate", out diagnostic);
                }
                // Only successful collision outputs may be reused. Empty immutable
                // tracks can animate IFL materials, but cannot alter this pose.
                if (_collisionOnly && MatchesCollisionInputs(samples, includeRenderRootDelta,
                        rootNodeIdentity, playerViewNode))
                { diagnostic = Success; return true; }
                // A failed sample may partially overwrite worlds or object state.
                _collisionPoseValid = false;
                GeometryStart = TextureStart = Triangles.Length;
                GeometryEnd = TextureEnd = 0;
                TribesShape shape = _plan.Shape;
                if (BuildCompositeNodeTransformSamples(shape, _sequences, samples, out diagnostic,
                        _locals, _nodeLayer, _selected, _nodeInterpolations) == null) return false;
                // TS ShapeInstance keeps fTransformList[0] identity; the bounds
                // path drives separate root motion, not the player's mount bones.
                if (rootNodeIdentity) _locals[0] = Matrix.Identity;
                // The same validated ordered node sampler serves eye/muzzle queries.
                // Node-only plans retain no mesh output or object-animation work.
                if (Triangles.Length == 0)
                {
                    if (_collisionOnly && BuildCompositeObjectPositionSamples(shape, _sequences, samples,
                        out diagnostic, _objects, _objectLayer) == null) return false;
                    BuildWorlds(_poseNodes, playerViewNode);
                    diagnostic = Success;
                    if (_collisionOnly)
                    {
                        for (int i = 0; i < samples.Count; i++) _collisionInputs[i] = samples[i];
                        _collisionInputCount = samples.Count;
                        _collisionRenderRootDelta = includeRenderRootDelta;
                        _collisionRootIdentity = rootNodeIdentity;
                        _collisionPlayerViewNode = playerViewNode;
                        _collisionPoseValid = true;
                    }
                    return true;
                }
                if (BuildCompositeObjectPositionSamples(shape, _sequences, samples, out diagnostic,
                        _objects, _objectLayer) == null)
                    return false;
                BuildWorlds(_detailNodes, playerViewNode);
                int output = 0;
                for (int ordinal = 0; ordinal < _plan.Detail.ObjectIndices.Count; ordinal++)
                {
                    int objectIndex = _plan.Detail.ObjectIndices[ordinal];
                    TribesShapeObject obj = shape.Objects[objectIndex];
                    if (obj.MeshIndex < 0) continue;
                    TribesShapeMeshBlock source = shape.Meshes[obj.MeshIndex];
                    ObjectSample state = _objects[objectIndex];
                    int frame = Math.Max(0, state.FrameIndex);
                    int firstVertex = source.Frames.Count == 0 ? 0 : source.Frames[frame].FirstVertex;
                    TribesFloat3 scale = source.Frames.Count == 0
                        ? (source.HasMeshScale ? source.MeshScale : new TribesFloat3(1, 1, 1)) : source.Frames[frame].Scale;
                    TribesFloat3 origin = source.Frames.Count == 0
                        ? (source.HasMeshScale ? source.MeshOrigin : default) : source.Frames[frame].Origin;
                    int textureOffset = Math.Max(0, state.TextureFrameIndex) * source.TextureVerticesPerFrame;
                    Matrix world = ApplyObjectOffset(_worlds[obj.NodeIndex], obj.Offset);
                    if (includeRenderRootDelta) world = Multiply(_rootDelta, world);
                    bool visible = IsVisible(obj, _objects, objectIndex);
                    ref var retained = ref _retainedObjects[objectIndex];
                    bool geometryChanged = !retained.Valid || retained.Visible != visible ||
                        visible && (retained.Frame != frame || !SameMatrix(retained.World, world));
                    bool textureChanged = !retained.Valid || retained.Visible != visible ||
                        visible && retained.TextureOffset != textureOffset;
                    if (!geometryChanged && !textureChanged)
                    {
                        output += source.Faces.Count;
                        continue;
                    }
                    if (source.Faces.Count > 0)
                    {
                        if (geometryChanged)
                        { GeometryStart = Math.Min(GeometryStart, output); GeometryEnd = output + source.Faces.Count; }
                        if (textureChanged)
                        { TextureStart = Math.Min(TextureStart, output); TextureEnd = output + source.Faces.Count; }
                    }
                    retained.Valid = false;
                    // One object pose has one normal transform, independent of
                    // its face vertices. Keep the inverse separate to preserve
                    // the one-shot sampler's floating-point operation order.
                    Matrix normalCofactors = default;
                    float normalInverse = 0f;
                    if (visible && source.Faces.Count > 0)
                    {
                        BuildNormalTransform(world, out normalCofactors, out normalInverse);
                        // Native CelAnimMesh transforms indexed points once before visiting
                        // faces. Reset for every object/sample; UVs remain per face corner.
                        Array.Clear(_vertexSampled, 0, _vertexSampled.Length);
                    }
                    for (int faceIndex = 0; faceIndex < source.Faces.Count; faceIndex++)
                    {
                        TribesShapeFace face = source.Faces[faceIndex];
                        // Keep topology stable: hidden authored objects have degenerate
                        // triangles, while their native frame/texture selection remains discrete.
                        var a = visible ? Vertex(source, world, firstVertex, face.Vertex2, face.Texture2, textureOffset, scale, origin, in normalCofactors, normalInverse, _vertices, _vertexSampled) : default;
                        var b = visible ? Vertex(source, world, firstVertex, face.Vertex1, face.Texture1, textureOffset, scale, origin, in normalCofactors, normalInverse, _vertices, _vertexSampled) : a;
                        var c = visible ? Vertex(source, world, firstVertex, face.Vertex0, face.Texture0, textureOffset, scale, origin, in normalCofactors, normalInverse, _vertices, _vertexSampled) : a;
                        Triangles[output++] = new TribesShapeStaticTriangle(objectIndex, obj.MeshIndex, face.MaterialIndex, a, b, c);
                    }
                    retained = new RetainedObject { Valid = true, Visible = visible,
                        World = world, Frame = frame, TextureOffset = textureOffset };
                }
                // Named image/muzzle transforms deliberately exclude the separate
                // render delta; retain their ordinary full ancestry for native pose queries.
                BuildWorlds(_poseNodes, playerViewNode);
                diagnostic = Success;
                return true;
            }

            public bool TryGetNodePose(string name, out TribesShapeStaticNodePose pose, out TribesDiagnostic diagnostic)
            {
                pose = default;
                if (name == null || !_nodeIndices.TryGetValue(name, out int index))
                {
                    // Resolve the complete immutable name set once, including duplicate
                    // detection. Retain the shape's own string, not caller-owned casing.
                    if (!TryResolveNodeIndex(_posePlan, name, out index, out diagnostic)) return false;
                    _nodeIndices.Add(_plan.Shape.Names[_plan.Shape.Nodes[index].NameIndex], index);
                }
                return TryCreateNodePose(_plan.Shape, name, _worlds[index], out pose, out diagnostic);
            }

            public TribesShapeCollisionNodePose DefaultCollisionRootDelta => RawCollisionPose(_rootDelta);

            private bool MatchesCollisionInputs(IReadOnlyList<TribesShapeStaticSequenceSample> samples,
                bool includeRenderRootDelta, bool rootNodeIdentity, int playerViewNode)
            {
                if (!_collisionPoseValid || samples.Count != _collisionInputCount ||
                    includeRenderRootDelta != _collisionRenderRootDelta ||
                    rootNodeIdentity != _collisionRootIdentity || playerViewNode != _collisionPlayerViewNode)
                    return false;
                for (int i = 0; i < samples.Count; i++)
                {
                    var sample = samples[i];
                    var previous = _collisionInputs[i];
                    if (sample.SequenceIndex != previous.SequenceIndex ||
                        _sequences[sample.SequenceIndex].Tracks.Count != 0 &&
                        BitConverter.SingleToInt32Bits(sample.NormalizedPosition) !=
                        BitConverter.SingleToInt32Bits(previous.NormalizedPosition)) return false;
                }
                return true;
            }

            // Export raw matrix columns, not the normalized named attachment axes.
            // TS node visibility defaults true; explicit owner overrides are separate
            // from the object visibility keys sampled here. Call after a successful sample.
            public void CopyCollisionPose(TribesShapeCollisionNodePose[] nodes,
                TribesShapeCollisionObjectState[] objects)
            {
                if (!_collisionOnly)
                    throw new InvalidOperationException("Create a collision-detail sampler first.");
                if (nodes == null || nodes.Length != _worlds.Length ||
                    objects == null || objects.Length != _objects.Length)
                    throw new ArgumentException("Collision buffers must match the decoded shape.");
                for (int i = 0; i < nodes.Length; i++) nodes[i] = RawCollisionPose(_worlds[i]);
                for (int i = 0; i < objects.Length; i++)
                    objects[i] = new TribesShapeCollisionObjectState(Math.Max(0, _objects[i].FrameIndex),
                        IsVisible(_plan.Shape.Objects[i], _objects, i));
            }

            private static TribesShapeCollisionNodePose RawCollisionPose(Matrix value) =>
                new TribesShapeCollisionNodePose(new TribesFloat3(value.X, value.Y, value.Z),
                    new TribesFloat3(value.M00, value.M10, value.M20),
                    new TribesFloat3(value.M01, value.M11, value.M21),
                    new TribesFloat3(value.M02, value.M12, value.M22));

            // Server Player::updateAnimation uses override 2: lowerback takes the height of
            // dummyalways root and the fixed view rotation. Node visibility uses the previous
            // transform key of its highest-priority thread (TS Shape::findTransformKeys).
            public void CopyPlayerCollisionPose(TribesShapeCollisionNodePose[] nodes,
                TribesShapeCollisionObjectState[] objects, int lowerBack, int alwaysRoot)
            {
                BuildWorlds(_poseNodes, lowerBack, _worlds[alwaysRoot].Z);
                CopyCollisionPose(nodes, objects);
                uint visibleFlag = _plan.Shape.Version <= 7 ? V7VisibleFlag : V8VisibleFlag;
                for (int i = _collisionInputCount - 1; i >= 0; i--)
                {
                    var sample = _collisionInputs[i];
                    var sequence = _sequences[sample.SequenceIndex];
                    foreach (var track in sequence.TrackArray)
                    {
                        if (track.TargetKind != TribesShapeTrackTargetKind.Node) continue;
                        if (!TryResolveTransformKeys(_plan.Shape, sequence, track, sample.NormalizedPosition,
                            out int previous, out _, out _, out var issue))
                            throw new InvalidOperationException(issue.ToString());
                        var pose = nodes[track.TargetIndex];
                        nodes[track.TargetIndex] = new TribesShapeCollisionNodePose(pose.Position, pose.AxisX,
                            pose.AxisY, pose.AxisZ, (track.Keys[previous].RawMaterialIndex & visibleFlag) != 0);
                    }
                }
            }

            private static bool SameMatrix(in Matrix a, in Matrix b) =>
                a.M00 == b.M00 && a.M01 == b.M01 && a.M02 == b.M02 &&
                a.M10 == b.M10 && a.M11 == b.M11 && a.M12 == b.M12 &&
                a.M20 == b.M20 && a.M21 == b.M21 && a.M22 == b.M22 &&
                a.X == b.X && a.Y == b.Y && a.Z == b.Z;
        }

        public static bool TryBuild(
            TribesShapePlan plan,
            out TribesShapeStaticMesh mesh,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            return TryBuild(
                plan, null, 0, null,
                out mesh, out diagnostic, limits);
        }

        public static bool TryBuildDetail(
            TribesShape shape,
            int detailIndex,
            out TribesShapeStaticMesh mesh,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            mesh = null;
            if (shape == null || detailIndex < 0 ||
                detailIndex >= shape.Details.Count)
                return Fail(
                    shape?.LogicalPath ?? string.Empty,
                    "shapeStaticMesh.detailIndex",
                    "index within decoded shape details",
                    Number(detailIndex), out diagnostic,
                    TribesDiagnosticCode.InvalidArgument);
            return TryBuild(
                new TribesShapePlan(
                    shape, shape.BuildDetailPlan(detailIndex)),
                out mesh, out diagnostic, limits);
        }

        // Node-only equivalent of the ordered composite mesh sampler.
        public static bool TryGetCompositePositionNodePoses(
            TribesShapePlan plan, IReadOnlyList<TribesShapeStaticSequenceSample> samples,
            IReadOnlyList<string> nodeNames, out TribesShapeStaticNodePose[] poses,
            out TribesDiagnostic diagnostic, TribesReadLimits limits = null)
        {
            poses = null;
            limits = limits ?? TribesReadLimits.Default;
            if (plan?.Shape == null || plan.Detail == null || samples == null ||
                samples.Count == 0 || samples.Count > limits.MaximumCollectionCount ||
                nodeNames == null || nodeNames.Count == 0 || nodeNames.Count > limits.MaximumCollectionCount)
                return Fail(plan?.Shape?.LogicalPath ?? string.Empty, "shapeStaticMesh.nodeSamples",
                    "bounded plan, samples and node names", "invalid", out diagnostic);
            if (!TribesShapeSequencePlanBuilder.TryBuildAll(plan, out var sequences, out diagnostic, limits))
                return false;
            var selected = new HashSet<int>();
            foreach (var sample in samples)
                if (sample.SequenceIndex < 0 || sample.SequenceIndex >= sequences.Length ||
                    !selected.Add(sample.SequenceIndex) || !Finite(sample.NormalizedPosition) ||
                    sample.NormalizedPosition < 0f || sample.NormalizedPosition > 1f)
                    return Fail(plan.Shape.LogicalPath, "shapeStaticMesh.nodeSamples",
                        "unique sequences and positions in [0,1]", "invalid", out diagnostic);
            if ((long)plan.Shape.Nodes.Count * WorkingBytesPerNode * (samples.Count + 1) > limits.MaximumInputBytes)
                return Fail(plan.Shape.LogicalPath, "shapeStaticMesh.nodeSamples",
                    "within configured byte limit", "exceeded", out diagnostic, TribesDiagnosticCode.InputTooLarge);
            Matrix?[] locals = BuildCompositeNodeTransformSamples(plan.Shape, sequences, samples, out diagnostic);
            if (locals == null) return false;
            Matrix[] worlds = BuildWorldTransforms(plan.Shape, plan.Detail, null, locals, out diagnostic);
            if (worlds == null) return false;
            var result = new TribesShapeStaticNodePose[nodeNames.Count];
            for (int index = 0; index < result.Length; index++)
                if (!TryResolveNodeIndex(plan, nodeNames[index], out int node, out diagnostic) ||
                    !TryCreateNodePose(plan.Shape, nodeNames[index], worlds[node], out result[index], out diagnostic))
                    return false;
            poses = result;
            return true;
        }

        public static bool TryGetDefaultNodePose(
            TribesShapePlan plan,
            string nodeName,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic)
        {
            return TryGetNodePose(
                plan, nodeName, null, out pose, out diagnostic);
        }

        public static bool TryGetDefaultNodePoseByPrefix(
            TribesShapePlan plan,
            string nodeNamePrefix,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic)
        {
            pose = default;
            if (!TryResolveNodeIndexByPrefix(
                    plan, nodeNamePrefix, out int selected, out string nodeName,
                    out diagnostic))
                return false;
            Matrix[] worlds = BuildWorldTransforms(
                plan.Shape, plan.Detail, null, null, out diagnostic);
            return worlds != null && TryCreateNodePose(
                plan.Shape, nodeName, worlds[selected], out pose,
                out diagnostic);
        }

        public static bool TryGetPositionNodePose(
            TribesShapePlan plan,
            int sequenceIndex,
            float normalizedPosition,
            string nodeName,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            pose = default;
            limits = limits ?? TribesReadLimits.Default;
            if (plan == null || plan.Shape == null || plan.Detail == null)
                return Fail(string.Empty, "shapeStaticMesh.nodePose",
                    "decoded shape detail plan", "missing",
                    out diagnostic);
            if (!TribesShapeSequencePlanBuilder.TryBuildAll(
                    plan, out TribesShapeSequencePlan[] sequences,
                    out diagnostic, limits))
                return false;
            if (sequenceIndex < 0 || sequenceIndex >= sequences.Length)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequenceIndex",
                    "index within decoded sequences",
                    Number(sequenceIndex), out diagnostic);
            if (!Finite(normalizedPosition) || normalizedPosition < 0f ||
                normalizedPosition > 1f)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequencePosition",
                    "finite normalized position in [0,1]",
                    normalizedPosition.ToString(
                        "R", CultureInfo.InvariantCulture), out diagnostic);
            return TryGetNodePose(
                plan, nodeName, sequences[sequenceIndex],
                normalizedPosition, out pose, out diagnostic);
        }

        private static bool TryGetNodePose(
            TribesShapePlan plan,
            string nodeName,
            TribesShapeSequencePlan sequence,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic) =>
            TryGetNodePose(
                plan, nodeName, sequence, null, out pose, out diagnostic);

        private static bool TryGetNodePose(
            TribesShapePlan plan,
            string nodeName,
            TribesShapeSequencePlan sequence,
            float? normalizedPosition,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic)
        {
            pose = default;
            diagnostic = default;
            if (!TryResolveNodeIndex(
                    plan, nodeName, out int selected, out diagnostic))
                return false;

            Matrix?[] samples = normalizedPosition.HasValue
                ? BuildNodeTransformSamples(
                    plan.Shape, sequence, normalizedPosition.Value,
                    out diagnostic)
                : null;
            if (normalizedPosition.HasValue && samples == null)
                return false;
            Matrix[] worlds = BuildWorldTransforms(
                plan.Shape, plan.Detail, null, samples, out diagnostic);
            if (worlds == null)
                return false;
            return TryCreateNodePose(
                plan.Shape, nodeName, worlds[selected],
                out pose, out diagnostic);
        }

        private static bool TryResolveNodeIndex(
            TribesShapePlan plan,
            string nodeName,
            out int selected,
            out TribesDiagnostic diagnostic)
        {
            selected = -1;
            if (plan == null || plan.Shape == null || plan.Detail == null ||
                string.IsNullOrWhiteSpace(nodeName))
                return Fail(plan?.Shape?.LogicalPath ?? string.Empty,
                    "shapeStaticMesh.nodePose",
                    "decoded detail and nonempty node name", "invalid",
                    out diagnostic);

            for (int ordinal = 0; ordinal < plan.Detail.NodeIndices.Count; ordinal++)
            {
                int nodeIndex = plan.Detail.NodeIndices[ordinal];
                if (nodeIndex < 0 || nodeIndex >= plan.Shape.Nodes.Count)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseIndex",
                        "node index within decoded shape",
                        Number(nodeIndex), out diagnostic);
                TribesShapeNode node = plan.Shape.Nodes[nodeIndex];
                if (node.NameIndex < 0)
                    continue;
                if (node.NameIndex >= plan.Shape.Names.Count)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseNameIndex",
                        "optional name index within decoded shape",
                        Number(node.NameIndex), out diagnostic);
                if (!string.Equals(
                        plan.Shape.Names[node.NameIndex], nodeName,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (selected >= 0)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseName",
                        "one matching node in selected detail", nodeName,
                        out diagnostic);
                selected = nodeIndex;
            }
            if (selected < 0)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.nodePoseName",
                    "named node in selected detail", nodeName,
                    out diagnostic);
            diagnostic = Success;
            return true;
        }

        private static bool TryResolveNodeIndexByPrefix(
            TribesShapePlan plan,
            string nodeNamePrefix,
            out int selected,
            out string selectedName,
            out TribesDiagnostic diagnostic)
        {
            selected = -1;
            selectedName = string.Empty;
            if (plan == null || plan.Shape == null || plan.Detail == null ||
                string.IsNullOrWhiteSpace(nodeNamePrefix))
                return Fail(plan?.Shape?.LogicalPath ?? string.Empty,
                    "shapeStaticMesh.nodePose",
                    "decoded detail and nonempty node prefix", "invalid",
                    out diagnostic);
            foreach (int nodeIndex in plan.Detail.NodeIndices)
            {
                if (nodeIndex < 0 || nodeIndex >= plan.Shape.Nodes.Count)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseIndex",
                        "node index within decoded shape",
                        Number(nodeIndex), out diagnostic);
                TribesShapeNode node = plan.Shape.Nodes[nodeIndex];
                if (node.NameIndex < 0)
                    continue;
                if (node.NameIndex >= plan.Shape.Names.Count)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseNameIndex",
                        "optional name index within decoded shape",
                        Number(node.NameIndex), out diagnostic);
                string name = plan.Shape.Names[node.NameIndex];
                if (!name.StartsWith(
                        nodeNamePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (selected >= 0)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.nodePoseNamePrefix",
                        "one matching node in selected detail",
                        nodeNamePrefix, out diagnostic);
                selected = nodeIndex;
                selectedName = name;
            }
            if (selected < 0)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.nodePoseNamePrefix",
                    "named node in selected detail", nodeNamePrefix,
                    out diagnostic);
            diagnostic = Success;
            return true;
        }

        private static bool TryCreateNodePose(
            TribesShape shape,
            string nodeName,
            Matrix world,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic)
        {
            pose = default;
            TribesFloat3 position = new TribesFloat3(
                world.X, world.Y, world.Z);
            if (!Finite(position.X) || !Finite(position.Y) ||
                !Finite(position.Z))
                return Fail(shape.LogicalPath,
                    "shapeStaticMesh.nodePosePosition",
                    "finite world position", nodeName, out diagnostic);
            try
            {
                pose = new TribesShapeStaticNodePose(
                    position,
                    Normalize(TransformDirection(
                        world, new TribesFloat3(1f, 0f, 0f))),
                    Normalize(TransformDirection(
                        world, new TribesFloat3(0f, 1f, 0f))),
                    Normalize(TransformDirection(
                        world, new TribesFloat3(0f, 0f, 1f))));
                diagnostic = Success;
                return true;
            }
            catch (OverflowException)
            {
                return Fail(shape.LogicalPath,
                    "shapeStaticMesh.nodePoseAxes",
                    "finite nondegenerate world axes", nodeName,
                    out diagnostic);
            }
        }

        public static bool TryBuildKeyframeSample(
            TribesShapePlan plan,
            int sequenceIndex,
            int keyframeOrdinal,
            out TribesShapeStaticMesh mesh,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            mesh = null;
            diagnostic = default;
            limits = limits ?? TribesReadLimits.Default;
            if (!TribesShapeSequencePlanBuilder.TryBuildAll(
                    plan, out TribesShapeSequencePlan[] sequences,
                    out diagnostic, limits))
                return false;
            if (sequenceIndex < 0 || sequenceIndex >= sequences.Length)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequenceIndex",
                    "index within decoded sequences",
                    Number(sequenceIndex), out diagnostic);
            if (keyframeOrdinal < 0)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.keyframeOrdinal",
                    "nonnegative selected ordinal",
                    Number(keyframeOrdinal), out diagnostic);
            return TryBuild(plan, sequences[sequenceIndex], keyframeOrdinal,
                null, out mesh, out diagnostic, limits);
        }

        public static bool TryBuildPositionSample(
            TribesShapePlan plan,
            int sequenceIndex,
            float normalizedPosition,
            out TribesShapeStaticMesh mesh,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            mesh = null;
            limits = limits ?? TribesReadLimits.Default;
            if (!TribesShapeSequencePlanBuilder.TryBuildAll(
                    plan, out TribesShapeSequencePlan[] sequences,
                    out diagnostic, limits))
                return false;
            if (sequenceIndex < 0 || sequenceIndex >= sequences.Length)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequenceIndex",
                    "index within decoded sequences",
                    Number(sequenceIndex), out diagnostic);
            if (!Finite(normalizedPosition) || normalizedPosition < 0f ||
                normalizedPosition > 1f)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequencePosition",
                    "finite normalized position in [0,1]",
                    normalizedPosition.ToString(
                        "R", CultureInfo.InvariantCulture), out diagnostic);
            return TryBuild(
                plan, sequences[sequenceIndex], 0, normalizedPosition,
                out mesh, out diagnostic, limits);
        }

        /// <summary>
        /// Samples ordered sequence layers into one mesh and named node pose.
        /// Caller order is effective low-to-high numeric thread priority.
        /// The first layer that tracks a node supplies its complete local
        /// transform. Object properties use the same first-writer rule per
        /// visibility, mesh-frame, and texture-frame property, so a later
        /// layer can still supply a property that earlier layers did not set.
        /// </summary>
        public static bool TryBuildCompositePositionSample(
            TribesShapePlan plan,
            IReadOnlyList<TribesShapeStaticSequenceSample> samples,
            string nodeName,
            out TribesShapeStaticMesh mesh,
            out TribesShapeStaticNodePose pose,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits = null)
        {
            mesh = null;
            pose = default;
            diagnostic = default;
            limits = limits ?? TribesReadLimits.Default;
            if (plan == null || plan.Shape == null || plan.Detail == null)
                return Fail(string.Empty, "shapeStaticMesh",
                    "decoded shape detail plan", "missing",
                    out diagnostic);
            if (samples == null || samples.Count == 0)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequenceSamples",
                    "nonempty ordered sequence sample collection",
                    samples == null ? "missing" : "0", out diagnostic);
            if (samples.Count > limits.MaximumCollectionCount)
                return Fail(plan.Shape.LogicalPath,
                    "shapeStaticMesh.sequenceSamples",
                    "within configured collection limit",
                    Number(samples.Count), out diagnostic,
                    TribesDiagnosticCode.CountOutOfRange);
            if (!TribesShapeSequencePlanBuilder.TryBuildAll(
                    plan, out TribesShapeSequencePlan[] sequences,
                    out diagnostic, limits))
                return false;
            if (!TryResolveNodeIndex(
                    plan, nodeName, out int selectedNode, out diagnostic))
                return false;

            var selectedSequences = new bool[sequences.Length];
            for (int index = 0; index < samples.Count; index++)
            {
                TribesShapeStaticSequenceSample sample = samples[index];
                if (sample.SequenceIndex < 0 ||
                    sample.SequenceIndex >= sequences.Length)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.sequenceIndex",
                        "index within decoded sequences",
                        Number(sample.SequenceIndex), out diagnostic);
                if (selectedSequences[sample.SequenceIndex])
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.sequenceSamples",
                        "one sample per decoded sequence",
                        Number(sample.SequenceIndex), out diagnostic);
                if (!Finite(sample.NormalizedPosition) ||
                    sample.NormalizedPosition < 0f ||
                    sample.NormalizedPosition > 1f)
                    return Fail(plan.Shape.LogicalPath,
                        "shapeStaticMesh.sequencePosition",
                        "finite normalized position in [0,1]",
                        sample.NormalizedPosition.ToString(
                            "R", CultureInfo.InvariantCulture),
                        out diagnostic);
                selectedSequences[sample.SequenceIndex] = true;
            }

            TribesShape shape = plan.Shape;
            try
            {
                if (shape.Nodes.Count > limits.MaximumCollectionCount ||
                    shape.Objects.Count > limits.MaximumCollectionCount ||
                    plan.Detail.NodeIndices.Count >
                        limits.MaximumCollectionCount ||
                    plan.Detail.ObjectIndices.Count >
                        limits.MaximumCollectionCount)
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.planCount",
                        "within configured collection limit", "exceeded",
                        out diagnostic,
                        TribesDiagnosticCode.CountOutOfRange);
                long retainedSampleBytes = checked(
                    (long)shape.Nodes.Count * WorkingBytesPerNode +
                    (long)shape.Objects.Count *
                        WorkingBytesPerObjectSample);
                long perLayerBytes = checked(
                    retainedSampleBytes + WorkingBytesPerSequenceSample);
                long workingBytes = checked(
                    retainedSampleBytes +
                    (long)samples.Count * perLayerBytes);
                if (workingBytes > limits.MaximumInputBytes)
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.outputBytes",
                        "within configured byte limit", Number(workingBytes),
                        out diagnostic, TribesDiagnosticCode.InputTooLarge);

                Matrix?[] transformSamples =
                    BuildCompositeNodeTransformSamples(
                        shape, sequences, samples, out diagnostic);
                if (transformSamples == null)
                    return false;
                ObjectSample[] objectSamples =
                    BuildCompositeObjectPositionSamples(
                        shape, sequences, samples, out diagnostic);
                if (objectSamples == null)
                    return false;
                if (!TryBuildPrepared(
                        plan, null, transformSamples, objectSamples,
                        workingBytes, out mesh, out Matrix[] worlds,
                        out diagnostic, limits))
                    return false;
                if (TryCreateNodePose(
                        shape, nodeName, worlds[selectedNode],
                        out pose, out diagnostic))
                    return true;
                mesh = null;
                pose = default;
                return false;
            }
            catch (OverflowException)
            {
                mesh = null;
                pose = default;
                return Fail(shape.LogicalPath, "shapeStaticMesh.layout",
                    "bounded composite-pose mesh", "overflow",
                    out diagnostic, TribesDiagnosticCode.CountOutOfRange);
            }
        }

        private static bool TryBuild(
            TribesShapePlan plan,
            TribesShapeSequencePlan sequence,
            int keyframeOrdinal,
            float? normalizedPosition,
            out TribesShapeStaticMesh mesh,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits)
        {
            mesh = null;
            diagnostic = default;
            limits = limits ?? TribesReadLimits.Default;
            if (plan == null || plan.Shape == null || plan.Detail == null)
                return Fail(string.Empty, "shapeStaticMesh",
                    "decoded shape detail plan", "missing",
                    out diagnostic);

            TribesShape shape = plan.Shape;
            try
            {
                if (shape.Nodes.Count > limits.MaximumCollectionCount ||
                    shape.Objects.Count > limits.MaximumCollectionCount ||
                    plan.Detail.NodeIndices.Count >
                        limits.MaximumCollectionCount ||
                    plan.Detail.ObjectIndices.Count >
                        limits.MaximumCollectionCount)
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.planCount",
                        "within configured collection limit", "exceeded",
                        out diagnostic,
                        TribesDiagnosticCode.CountOutOfRange);
                long workingBytes = checked(
                    (long)shape.Nodes.Count * WorkingBytesPerNode +
                    (sequence == null ? 0L :
                        (long)shape.Objects.Count *
                        WorkingBytesPerObjectSample));
                if (workingBytes > limits.MaximumInputBytes)
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.outputBytes",
                        "within configured byte limit", Number(workingBytes),
                        out diagnostic, TribesDiagnosticCode.InputTooLarge);

                int[] transformOverrides = normalizedPosition.HasValue
                    ? null
                    : BuildNodeTransformOverrides(
                        shape, sequence, keyframeOrdinal, out diagnostic);
                if (sequence != null && transformOverrides == null)
                {
                    if (!normalizedPosition.HasValue)
                        return false;
                }
                Matrix?[] transformSamples = normalizedPosition.HasValue
                    ? BuildNodeTransformSamples(
                        shape, sequence, normalizedPosition.Value,
                        out diagnostic)
                    : null;
                if (normalizedPosition.HasValue && transformSamples == null)
                    return false;
                ObjectSample[] objectSamples = normalizedPosition.HasValue
                    ? BuildObjectPositionSamples(
                        shape, sequence, normalizedPosition.Value,
                        out diagnostic)
                    : BuildObjectSamples(
                        shape, sequence, keyframeOrdinal, out diagnostic);
                if (sequence != null && objectSamples == null)
                    return false;

                return TryBuildPrepared(
                    plan, transformOverrides, transformSamples, objectSamples,
                    workingBytes, out mesh, out _, out diagnostic, limits);
            }
            catch (OverflowException)
            {
                return Fail(shape.LogicalPath, "shapeStaticMesh.layout",
                    "bounded default-pose mesh", "overflow",
                    out diagnostic, TribesDiagnosticCode.CountOutOfRange);
            }
        }

        private static bool TryBuildPrepared(
            TribesShapePlan plan,
            int[] transformOverrides,
            Matrix?[] transformSamples,
            ObjectSample[] objectSamples,
            long workingBytes,
            out TribesShapeStaticMesh mesh,
            out Matrix[] worlds,
            out TribesDiagnostic diagnostic,
            TribesReadLimits limits)
        {
            mesh = null;
            worlds = null;
            TribesShape shape = plan.Shape;
            long triangleCount = 0;
            foreach (int objectIndex in plan.Detail.ObjectIndices)
            {
                if (objectIndex < 0 || objectIndex >= shape.Objects.Count)
                    return Fail(shape.LogicalPath, "shapeStaticMesh.object",
                        "object index within decoded shape",
                        Number(objectIndex), out diagnostic);
                TribesShapeObject shapeObject = shape.Objects[objectIndex];
                if (!IsVisible(shapeObject, objectSamples, objectIndex))
                    continue;
                int meshIndex = shapeObject.MeshIndex;
                if (meshIndex < 0)
                    continue;
                if (meshIndex >= shape.Meshes.Count)
                    return Fail(shape.LogicalPath, "shapeStaticMesh.mesh",
                        "mesh index within decoded shape",
                        Number(meshIndex), out diagnostic);
                triangleCount = checked(
                    triangleCount + shape.Meshes[meshIndex].Faces.Count);
            }
            if (triangleCount > limits.MaximumCollectionCount)
                return Fail(shape.LogicalPath,
                    "shapeStaticMesh.triangles",
                    "within configured collection limit",
                    Number(triangleCount), out diagnostic,
                    TribesDiagnosticCode.CountOutOfRange);
            long outputBytes = checked(
                workingBytes + triangleCount * OutputBytesPerTriangle);
            if (outputBytes > limits.MaximumInputBytes)
                return Fail(shape.LogicalPath,
                    "shapeStaticMesh.outputBytes",
                    "within configured byte limit", Number(outputBytes),
                    out diagnostic, TribesDiagnosticCode.InputTooLarge);

            worlds = BuildWorldTransforms(
                shape, plan.Detail, transformOverrides,
                transformSamples, out diagnostic);
            if (worlds == null)
                return false;

            var triangles =
                new TribesShapeStaticTriangle[(int)triangleCount];
            int outputIndex = 0;
            foreach (int objectIndex in plan.Detail.ObjectIndices)
            {
                TribesShapeObject shapeObject = shape.Objects[objectIndex];
                if (!IsVisible(shapeObject, objectSamples, objectIndex))
                    continue;
                if (shapeObject.MeshIndex < 0)
                    continue;
                TribesShapeMeshBlock source =
                    shape.Meshes[shapeObject.MeshIndex];
                int frameIndex = objectSamples == null ||
                    objectSamples[objectIndex].FrameIndex < 0
                    ? 0
                    : objectSamples[objectIndex].FrameIndex;
                int firstVertex = source.Frames.Count == 0
                    ? 0
                    : source.Frames[frameIndex].FirstVertex;
                TribesFloat3 scale = source.Frames.Count == 0
                    ? (source.HasMeshScale
                        ? source.MeshScale
                        : new TribesFloat3(1f, 1f, 1f))
                    : source.Frames[frameIndex].Scale;
                TribesFloat3 origin = source.Frames.Count == 0
                    ? (source.HasMeshScale
                        ? source.MeshOrigin
                        : default(TribesFloat3))
                    : source.Frames[frameIndex].Origin;
                int textureOffset = objectSamples == null ||
                    objectSamples[objectIndex].TextureFrameIndex < 0
                    ? 0
                    : checked(objectSamples[objectIndex].TextureFrameIndex *
                        source.TextureVerticesPerFrame);
                Matrix world = ApplyObjectOffset(
                    worlds[shapeObject.NodeIndex], shapeObject.Offset);

                foreach (TribesShapeFace face in source.Faces)
                {
                    // The pinned renderer emits v3, v2, v1 and pairs the
                    // corresponding texture vertices in the same order.
                    triangles[outputIndex++] =
                        new TribesShapeStaticTriangle(
                            objectIndex, shapeObject.MeshIndex,
                            face.MaterialIndex,
                            Vertex(source, world, firstVertex,
                                face.Vertex2, face.Texture2,
                                textureOffset, scale, origin),
                            Vertex(source, world, firstVertex,
                                face.Vertex1, face.Texture1,
                                textureOffset, scale, origin),
                            Vertex(source, world, firstVertex,
                                face.Vertex0, face.Texture0,
                                textureOffset, scale, origin));
                }
            }

            mesh = new TribesShapeStaticMesh(triangles);
            diagnostic = Success;
            return true;
        }

        private static Matrix[] BuildWorldTransforms(
            TribesShape shape,
            TribesShapeDetailPlan detail,
            int[] transformOverrides,
            Matrix?[] transformSamples,
            out TribesDiagnostic diagnostic,
            Matrix[] buffer = null, bool[] includedBuffer = null, Matrix[] defaultLocals = null,
            int playerViewNode = -1)
        {
            var worlds = buffer ?? new Matrix[shape.Nodes.Count];
            var included = includedBuffer ?? new bool[shape.Nodes.Count];
            Array.Clear(included, 0, included.Length);
            for (int ordinal = 0; ordinal < detail.NodeIndices.Count; ordinal++)
            {
                int nodeIndex = detail.NodeIndices[ordinal];
                if (nodeIndex < 0 || nodeIndex >= shape.Nodes.Count)
                {
                    Fail(shape.LogicalPath, "shapeStaticMesh.node",
                        "node index within decoded shape", Number(nodeIndex),
                        out diagnostic);
                    return null;
                }
                TribesShapeNode node = shape.Nodes[nodeIndex];
                Matrix local = transformSamples != null &&
                        transformSamples[nodeIndex].HasValue
                    ? transformSamples[nodeIndex].Value
                    : defaultLocals != null && transformOverrides == null
                        ? defaultLocals[nodeIndex]
                        : LocalTransform(shape, node,
                            transformOverrides == null
                                ? -1
                                : transformOverrides[nodeIndex]);
                if (node.ParentNodeIndex >= 0 && included[node.ParentNodeIndex])
                {
                    Matrix parent = worlds[node.ParentNodeIndex];
                    if (nodeIndex == playerViewNode && transformSamples != null && transformSamples[nodeIndex].HasValue)
                    {
                        // TS::NodeInstance::animateThis override1: PlayerViewOverride
                        // replaces lowerback parent rotation with native +90 yaw,
                        // preserving its animated translation for body AND mounts.
                        parent = new Matrix { M01 = -1f, M10 = 1f, M22 = 1f,
                            X = parent.X, Y = parent.Y, Z = parent.Z };
                    }
                    worlds[nodeIndex] = Multiply(parent, local);
                }
                else worlds[nodeIndex] = local;
                included[nodeIndex] = true;
            }
            for (int ordinal = 0; ordinal < detail.ObjectIndices.Count; ordinal++)
            {
                int objectIndex = detail.ObjectIndices[ordinal];
                int nodeIndex = shape.Objects[objectIndex].NodeIndex;
                if (nodeIndex < 0 || nodeIndex >= included.Length ||
                    !included[nodeIndex])
                {
                    Fail(shape.LogicalPath, "shapeStaticMesh.objectNode",
                        "object attached to selected detail node",
                        Number(nodeIndex), out diagnostic);
                    return null;
                }
            }
            diagnostic = Success;
            return worlds;
        }

        private static int[] BuildNodeTransformOverrides(
            TribesShape shape,
            TribesShapeSequencePlan sequence,
            int keyframeOrdinal,
            out TribesDiagnostic diagnostic)
        {
            if (sequence == null)
            {
                diagnostic = Success;
                return null;
            }

            var result = new int[shape.Nodes.Count];
            for (int index = 0; index < result.Length; index++)
                result[index] = -1;
            foreach (TribesShapeTrackPlan track in sequence.Tracks)
            {
                if (track.TargetKind != TribesShapeTrackTargetKind.Node)
                    continue;
                if (track.TargetIndex < 0 ||
                    track.TargetIndex >= result.Length)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeNode",
                        "node index within decoded shape",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (result[track.TargetIndex] >= 0)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeNode",
                        "one node track per selected sequence",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (keyframeOrdinal >= track.KeyframeCount)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeOrdinal",
                        "ordinal within every selected node track",
                        Number(keyframeOrdinal), out diagnostic);
                    return null;
                }

                uint rawIndex = track.GetKeyframe(
                    keyframeOrdinal).RawTransformIndex;
                if (rawIndex >= shape.Transforms.Count)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeTransformIndex",
                        "exact index within decoded transforms",
                        rawIndex.ToString(CultureInfo.InvariantCulture),
                        out diagnostic);
                    return null;
                }
                result[track.TargetIndex] = (int)rawIndex;
            }
            diagnostic = Success;
            return result;
        }

        private static Matrix?[] BuildNodeTransformSamples(
            TribesShape shape,
            TribesShapeSequencePlan sequence,
            float normalizedPosition,
            out TribesDiagnostic diagnostic,
            Matrix?[] buffer = null, bool[] selectedBuffer = null,
            Matrix?[] higherPriority = null, RetainedNodeInterpolation[] interpolations = null)
        {
            var result = buffer ?? new Matrix?[shape.Nodes.Count];
            var selected = selectedBuffer ?? new bool[shape.Nodes.Count];
            Array.Clear(result, 0, result.Length);
            Array.Clear(selected, 0, selected.Length);
            TribesShapeTrackPlan[] tracks = sequence.TrackArray;
            for (int trackIndex = 0; trackIndex < tracks.Length; trackIndex++)
            {
                TribesShapeTrackPlan track = tracks[trackIndex];
                if (track.TargetKind != TribesShapeTrackTargetKind.Node)
                    continue;
                if (track.TargetIndex < 0 ||
                    track.TargetIndex >= result.Length)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeNode",
                        "node index within decoded shape",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (selected[track.TargetIndex])
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeNode",
                        "one node track per selected sequence",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                selected[track.TargetIndex] = true;
                if (!TryResolveTransformKeys(
                        shape, sequence, track, normalizedPosition,
                        out int previous, out int next,
                        out float interpolation, out diagnostic))
                    return null;
                TribesShapeKeyframe[] keys = track.Keys;
                uint previousIndex = keys[previous].RawTransformIndex;
                uint nextIndex = keys[next].RawTransformIndex;
                if (previousIndex >= shape.Transforms.Count ||
                    nextIndex >= shape.Transforms.Count)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeTransformIndex",
                        "exact indices within decoded transforms",
                        previousIndex.ToString(
                            CultureInfo.InvariantCulture) + "," +
                        nextIndex.ToString(CultureInfo.InvariantCulture),
                        out diagnostic);
                    return null;
                }
                // Still validate shadowed tracks; only their discarded arithmetic is skipped.
                if (higherPriority != null && higherPriority[track.TargetIndex].HasValue)
                    continue;
                if (interpolations != null)
                {
                    int interpolationBits = BitConverter.SingleToInt32Bits(interpolation);
                    ref var retained = ref interpolations[track.TargetIndex];
                    if (!retained.Valid || retained.Previous != previousIndex ||
                        retained.Next != nextIndex || retained.InterpolationBits != interpolationBits)
                    {
                        if (!retained.Valid || retained.Previous != previousIndex || retained.Next != nextIndex)
                            retained.Pair = KeyPair.Of(shape.Transforms[(int)previousIndex], shape.Transforms[(int)nextIndex]);
                        retained.Local = retained.Pair.Interpolate(interpolation);
                        retained.Previous = previousIndex;
                        retained.Next = nextIndex;
                        retained.InterpolationBits = interpolationBits;
                        retained.Valid = true;
                    }
                    // Validation precedes lookup. Later failures need not invalidate this
                    // pure local result; root/view overrides modify a separate buffer.
                    result[track.TargetIndex] = retained.Local;
                    continue;
                }
                result[track.TargetIndex] = InterpolateLocalTransform(
                    shape.Transforms[(int)previousIndex],
                    shape.Transforms[(int)nextIndex], interpolation);
            }
            diagnostic = Success;
            return result;
        }

        private static Matrix?[] BuildCompositeNodeTransformSamples(
            TribesShape shape,
            IReadOnlyList<TribesShapeSequencePlan> sequences,
            IReadOnlyList<TribesShapeStaticSequenceSample> samples,
            out TribesDiagnostic diagnostic,
            Matrix?[] buffer = null, Matrix?[] layerBuffer = null, bool[] selectedBuffer = null,
            RetainedNodeInterpolation[] interpolations = null)
        {
            var result = buffer ?? new Matrix?[shape.Nodes.Count];
            Array.Clear(result, 0, result.Length);
            for (int sampleIndex = 0;
                sampleIndex < samples.Count; sampleIndex++)
            {
                TribesShapeStaticSequenceSample sample = samples[sampleIndex];
                Matrix?[] layer = BuildNodeTransformSamples(
                    shape, sequences[sample.SequenceIndex],
                    sample.NormalizedPosition, out diagnostic, layerBuffer, selectedBuffer,
                    buffer == null ? null : result, interpolations);
                if (layer == null)
                    return null;

                for (int nodeIndex = 0;
                    nodeIndex < layer.Length; nodeIndex++)
                {
                    if (result[nodeIndex].HasValue ||
                        !layer[nodeIndex].HasValue)
                        continue;
                    Matrix selected = layer[nodeIndex].GetValueOrDefault();
                    if (!Finite(selected))
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.compositeNodeTransform",
                            "finite first-priority sequence transform",
                            Number(nodeIndex), out diagnostic);
                        return null;
                    }
                    result[nodeIndex] = selected;
                }
            }
            diagnostic = Success;
            return result;
        }

        private static bool TryResolveTransformKeys(
            TribesShape shape,
            TribesShapeSequencePlan sequence,
            TribesShapeTrackPlan track,
            float normalizedPosition,
            out int previous,
            out int next,
            out float interpolation,
            out TribesDiagnostic diagnostic)
        {
            previous = -1;
            next = track.KeyframeCount;
            interpolation = 0f;
            if (track.KeyframeCount <= 0)
                return Fail(shape.LogicalPath,
                    "shapeStaticMesh.sequenceTrackKeys",
                    "at least one keyframe", "0", out diagnostic);
            if (!TryValidateTrackPositions(shape, track, sequence.Sequence.Cyclic != 0, out diagnostic))
                return false;
            TribesShapeKeyframe[] keys = track.Keys;

            int checkIndex = Math.Min(
                track.KeyframeCount - 1,
                (int)(normalizedPosition *
                    (track.KeyframeCount - .01f)));
            while (previous + 1 < next)
            {
                float checkPosition =
                    keys[checkIndex].Position;
                if (!Finite(checkPosition))
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframePosition",
                        "finite ordered sequence position",
                        checkPosition.ToString(
                            "R", CultureInfo.InvariantCulture),
                        out diagnostic);
                if (checkPosition <= normalizedPosition + .001f)
                    previous = checkIndex;
                if (checkPosition >= normalizedPosition - .001f)
                    next = checkIndex;
                checkIndex = (previous + next) >> 1;
            }

            bool cyclic = sequence.Sequence.Cyclic != 0;
            float denominator;
            float samplePosition = normalizedPosition;
            if (cyclic)
            {
                if (previous < 0)
                {
                    previous = track.KeyframeCount - 1;
                    samplePosition += 1f;
                    denominator = keys[next].Position -
                        keys[previous].Position + 1f;
                }
                else if (next == track.KeyframeCount)
                {
                    next = 0;
                    denominator = keys[next].Position + 1f -
                        keys[previous].Position;
                }
                else
                {
                    denominator = keys[next].Position -
                        keys[previous].Position;
                }
                if (previous == next)
                    interpolation = 0f;
                else if (Math.Abs(denominator) <= .000001f)
                    interpolation = Math.Abs(samplePosition -
                        keys[previous].Position) <= .000001f
                        ? 0f : 1f;
                else
                    interpolation = (samplePosition -
                        keys[previous].Position) / denominator;
            }
            else if (previous < 0)
            {
                previous = 0;
                interpolation = 0f;
            }
            else if (next == track.KeyframeCount)
            {
                next = track.KeyframeCount - 1;
                interpolation = 1f;
            }
            else if (previous == next)
            {
                interpolation = 0f;
            }
            else
            {
                denominator = keys[next].Position -
                    keys[previous].Position;
                interpolation = Math.Abs(denominator) <= .000001f
                    ? 0f
                    : (normalizedPosition -
                        keys[previous].Position) / denominator;
            }
            interpolation = Math.Max(0f, Math.Min(1f, interpolation));
            diagnostic = Success;
            return true;
        }

        private static ObjectSample[] BuildObjectPositionSamples(
            TribesShape shape,
            TribesShapeSequencePlan sequence,
            float normalizedPosition,
            out TribesDiagnostic diagnostic, ObjectSample[] buffer = null)
        {
            var result = buffer ?? new ObjectSample[shape.Objects.Count];
            Array.Clear(result, 0, result.Length);
            for (int index = 0; index < result.Length; index++)
            {
                result[index].FrameIndex = -1;
                result[index].TextureFrameIndex = -1;
            }
            uint visibleFlag = shape.Version <= 7
                ? V7VisibleFlag : V8VisibleFlag;
            uint mattersFlag = shape.Version <= 7
                ? V7VisibilityMattersFlag : V8VisibilityMattersFlag;
            uint frameMattersFlag = shape.Version <= 7
                ? V7FrameMattersFlag : V8FrameMattersFlag;
            uint materialMattersFlag = shape.Version <= 7
                ? V7MaterialMattersFlag : V8MaterialMattersFlag;
            uint materialIndexMask = shape.Version <= 7
                ? V7MaterialIndexMask : V8MaterialIndexMask;
            TribesShapeTrackPlan[] tracks = sequence.TrackArray;
            for (int trackIndex = 0; trackIndex < tracks.Length; trackIndex++)
            {
                TribesShapeTrackPlan track = tracks[trackIndex];
                if (track.TargetKind != TribesShapeTrackTargetKind.Object)
                    continue;
                if (track.TargetIndex < 0 ||
                    track.TargetIndex >= result.Length)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObject",
                        "object index within decoded shape",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (result[track.TargetIndex].Visibility != 0)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObject",
                        "one object track per selected sequence",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (track.KeyframeCount <= 0)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.sequenceTrackKeys",
                        "at least one keyframe", "0", out diagnostic);
                    return null;
                }
                if (!TryValidateTrackPositions(
                        shape, track, sequence.Sequence.Cyclic != 0, out diagnostic))
                    return null;
                TribesShapeKeyframe[] keys = track.Keys;
                int ordinal = -1;
                for (int index = 0; index < track.KeyframeCount; index++)
                {
                    TribesShapeKeyframe candidate =
                        keys[index];
                    if (!Finite(candidate.Position) ||
                        candidate.Position < 0f ||
                        candidate.Position > 1f)
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.keyframePosition",
                            "finite ordered sequence position",
                            candidate.Position.ToString(
                                "R", CultureInfo.InvariantCulture),
                            out diagnostic);
                        return null;
                    }
                    if (candidate.Position <= normalizedPosition)
                        ordinal = index;
                    else
                        break;
                }
                if (ordinal < 0)
                    ordinal = sequence.Sequence.Cyclic != 0
                        ? track.KeyframeCount - 1 : 0;
                TribesShapeKeyframe keyframe =
                    keys[ordinal];
                uint raw = keyframe.RawMaterialIndex;
                result[track.TargetIndex].Visibility =
                    (raw & mattersFlag) == 0
                    ? TrackedDefaultVisibility
                    : (raw & visibleFlag) == 0
                        ? TrackedHidden : TrackedVisible;

                TribesShapeObject shapeObject =
                    shape.Objects[track.TargetIndex];
                if ((raw & (frameMattersFlag | materialMattersFlag)) == 0)
                    continue;
                if (shapeObject.MeshIndex < 0 ||
                    shapeObject.MeshIndex >= shape.Meshes.Count)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObjectMesh",
                        "object with decoded mesh for sampled frame data",
                        Number(shapeObject.MeshIndex), out diagnostic);
                    return null;
                }
                TribesShapeMeshBlock mesh =
                    shape.Meshes[shapeObject.MeshIndex];
                if ((raw & frameMattersFlag) != 0)
                {
                    if (keyframe.RawTransformIndex >= mesh.Frames.Count)
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.keyframeFrameIndex",
                            "exact index within decoded mesh frames",
                            keyframe.RawTransformIndex.ToString(
                                CultureInfo.InvariantCulture),
                            out diagnostic);
                        return null;
                    }
                    result[track.TargetIndex].FrameIndex =
                        (int)keyframe.RawTransformIndex;
                }
                if ((raw & materialMattersFlag) != 0)
                {
                    uint textureFrameIndex = raw & materialIndexMask;
                    long firstTexture = checked(
                        (long)textureFrameIndex *
                        mesh.TextureVerticesPerFrame);
                    if (mesh.TextureVerticesPerFrame <= 0 ||
                        firstTexture + mesh.TextureVerticesPerFrame >
                        mesh.TextureVertices.Count)
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.keyframeTextureFrameIndex",
                            "exact index within decoded texture frames",
                            textureFrameIndex.ToString(
                                CultureInfo.InvariantCulture),
                            out diagnostic);
                        return null;
                    }
                    result[track.TargetIndex].TextureFrameIndex =
                        (int)textureFrameIndex;
                }
            }
            diagnostic = Success;
            return result;
        }

        private static ObjectSample[] BuildCompositeObjectPositionSamples(
            TribesShape shape,
            IReadOnlyList<TribesShapeSequencePlan> sequences,
            IReadOnlyList<TribesShapeStaticSequenceSample> samples,
            out TribesDiagnostic diagnostic,
            ObjectSample[] buffer = null, ObjectSample[] layerBuffer = null)
        {
            var result = buffer ?? new ObjectSample[shape.Objects.Count];
            Array.Clear(result, 0, result.Length);
            for (int objectIndex = 0;
                objectIndex < result.Length; objectIndex++)
            {
                result[objectIndex].FrameIndex = -1;
                result[objectIndex].TextureFrameIndex = -1;
            }

            for (int sampleIndex = 0;
                sampleIndex < samples.Count; sampleIndex++)
            {
                TribesShapeStaticSequenceSample sample = samples[sampleIndex];
                ObjectSample[] layer = BuildObjectPositionSamples(
                    shape, sequences[sample.SequenceIndex],
                    sample.NormalizedPosition, out diagnostic, layerBuffer);
                if (layer == null)
                    return null;
                for (int objectIndex = 0;
                    objectIndex < layer.Length; objectIndex++)
                {
                    ObjectSample incoming = layer[objectIndex];
                    if (incoming.Visibility == 0)
                        continue;
                    bool incomingWritesVisibility =
                        incoming.Visibility != TrackedDefaultVisibility;
                    bool currentWritesVisibility =
                        result[objectIndex].Visibility != 0 &&
                        result[objectIndex].Visibility !=
                            TrackedDefaultVisibility;
                    if (!currentWritesVisibility &&
                        incomingWritesVisibility)
                        result[objectIndex].Visibility = incoming.Visibility;
                    else if (result[objectIndex].Visibility == 0)
                        result[objectIndex].Visibility =
                            TrackedDefaultVisibility;

                    if (result[objectIndex].FrameIndex < 0 &&
                        incoming.FrameIndex >= 0)
                        result[objectIndex].FrameIndex = incoming.FrameIndex;

                    if (result[objectIndex].TextureFrameIndex < 0 &&
                        incoming.TextureFrameIndex >= 0)
                        result[objectIndex].TextureFrameIndex =
                            incoming.TextureFrameIndex;
                }
            }
            diagnostic = Success;
            return result;
        }

        private static bool TryValidateTrackPositions(
            TribesShape shape,
            TribesShapeTrackPlan track,
            bool cyclic,
            out TribesDiagnostic diagnostic)
        {
            if (track.NormalizedPositionsValidated)
            { diagnostic = Success; return true; }
            // Retail flyer.dts contains cyclic tracks with another run after a
            // complete 0..1 run. TS samples the authored order: transform keys
            // use the native bracket search, and cel keys stop at the first later key.
            bool completeCycle = cyclic && track.FirstPosition == 0f && track.LastPosition == 1f;
            float previous = float.NegativeInfinity;
            for (int index = 0; index < track.KeyframeCount; index++)
            {
                float position = track.GetKeyframe(index).Position;
                if (!Finite(position) || position < 0f || position > 1f ||
                    position < previous && !(completeCycle && previous == 1f))
                    return Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframePosition",
                        "finite ordered keys in [0,1] within each complete cyclic run",
                        position.ToString(
                            "R", CultureInfo.InvariantCulture),
                        out diagnostic);
                previous = position;
            }
            track.NormalizedPositionsValidated = true;
            diagnostic = Success;
            return true;
        }

        private static ObjectSample[] BuildObjectSamples(
            TribesShape shape,
            TribesShapeSequencePlan sequence,
            int keyframeOrdinal,
            out TribesDiagnostic diagnostic)
        {
            if (sequence == null)
            {
                diagnostic = Success;
                return null;
            }

            var result = new ObjectSample[shape.Objects.Count];
            for (int index = 0; index < result.Length; index++)
            {
                result[index].FrameIndex = -1;
                result[index].TextureFrameIndex = -1;
            }
            uint visibleFlag = shape.Version <= 7
                ? V7VisibleFlag
                : V8VisibleFlag;
            uint mattersFlag = shape.Version <= 7
                ? V7VisibilityMattersFlag
                : V8VisibilityMattersFlag;
            uint frameMattersFlag = shape.Version <= 7
                ? V7FrameMattersFlag
                : V8FrameMattersFlag;
            uint materialMattersFlag = shape.Version <= 7
                ? V7MaterialMattersFlag
                : V8MaterialMattersFlag;
            uint materialIndexMask = shape.Version <= 7
                ? V7MaterialIndexMask
                : V8MaterialIndexMask;
            foreach (TribesShapeTrackPlan track in sequence.Tracks)
            {
                if (track.TargetKind != TribesShapeTrackTargetKind.Object)
                    continue;
                if (track.TargetIndex < 0 ||
                    track.TargetIndex >= result.Length)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObject",
                        "object index within decoded shape",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (result[track.TargetIndex].Visibility != 0)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObject",
                        "one object track per selected sequence",
                        Number(track.TargetIndex), out diagnostic);
                    return null;
                }
                if (keyframeOrdinal >= track.KeyframeCount)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeOrdinal",
                        "ordinal within every selected object track",
                        Number(keyframeOrdinal), out diagnostic);
                    return null;
                }

                TribesShapeKeyframe keyframe = track.GetKeyframe(
                    keyframeOrdinal);
                uint raw = keyframe.RawMaterialIndex;
                result[track.TargetIndex].Visibility =
                    (raw & mattersFlag) == 0
                    ? TrackedDefaultVisibility
                    : (raw & visibleFlag) == 0
                        ? TrackedHidden
                        : TrackedVisible;

                TribesShapeObject shapeObject =
                    shape.Objects[track.TargetIndex];
                if ((raw & (frameMattersFlag | materialMattersFlag)) == 0)
                    continue;
                if (shapeObject.MeshIndex < 0 ||
                    shapeObject.MeshIndex >= shape.Meshes.Count)
                {
                    Fail(shape.LogicalPath,
                        "shapeStaticMesh.keyframeObjectMesh",
                        "object with decoded mesh for sampled frame data",
                        Number(shapeObject.MeshIndex), out diagnostic);
                    return null;
                }
                TribesShapeMeshBlock mesh =
                    shape.Meshes[shapeObject.MeshIndex];
                if ((raw & frameMattersFlag) != 0)
                {
                    if (keyframe.RawTransformIndex >= mesh.Frames.Count)
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.keyframeFrameIndex",
                            "exact index within decoded mesh frames",
                            keyframe.RawTransformIndex.ToString(
                                CultureInfo.InvariantCulture),
                            out diagnostic);
                        return null;
                    }
                    result[track.TargetIndex].FrameIndex =
                        (int)keyframe.RawTransformIndex;
                }
                if ((raw & materialMattersFlag) != 0)
                {
                    uint textureFrameIndex = raw & materialIndexMask;
                    long firstTexture = checked(
                        (long)textureFrameIndex *
                        mesh.TextureVerticesPerFrame);
                    if (mesh.TextureVerticesPerFrame <= 0 ||
                        firstTexture + mesh.TextureVerticesPerFrame >
                            mesh.TextureVertices.Count)
                    {
                        Fail(shape.LogicalPath,
                            "shapeStaticMesh.keyframeTextureFrameIndex",
                            "exact index within decoded texture frames",
                            textureFrameIndex.ToString(
                                CultureInfo.InvariantCulture),
                            out diagnostic);
                        return null;
                    }
                    result[track.TargetIndex].TextureFrameIndex =
                        (int)textureFrameIndex;
                }
            }
            diagnostic = Success;
            return result;
        }

        private static Matrix LocalTransform(
            TribesShape shape,
            TribesShapeNode node,
            int transformOverride)
        {
            int transformIndex = transformOverride >= 0
                ? transformOverride
                : node.DefaultTransformIndex;
            if (transformIndex < 0)
                return Matrix.Identity;
            TribesShapeTransform transform =
                shape.Transforms[transformIndex];
            return TransformMatrix(
                transform.Rotation.Expand(), transform.Translation,
                transform.HasScale
                    ? transform.Scale
                    : new TribesFloat3(1f, 1f, 1f));
        }

        private static Matrix InterpolateLocalTransform(
            TribesShapeTransform previous,
            TribesShapeTransform next,
            float interpolation) => KeyPair.Of(previous, next).Interpolate(interpolation);

        // One key pair's decoded transforms and slerp arc: between keys only t changes.
        private struct KeyPair
        {
            internal RotationArc Arc;
            internal TribesQuaternionFloat PreviousRotation, NextRotation;
            internal TribesFloat3 PreviousTranslation, NextTranslation, PreviousScale, NextScale;

            internal static KeyPair Of(TribesShapeTransform previous, TribesShapeTransform next)
            {
                var pair = new KeyPair
                {
                    PreviousRotation = previous.Rotation.Expand(),
                    NextRotation = next.Rotation.Expand(),
                    PreviousTranslation = previous.Translation,
                    NextTranslation = next.Translation,
                    PreviousScale = previous.HasScale ? previous.Scale : new TribesFloat3(1f, 1f, 1f),
                    NextScale = next.HasScale ? next.Scale : new TribesFloat3(1f, 1f, 1f),
                };
                pair.Arc = RotationArc.Of(pair.PreviousRotation, pair.NextRotation);
                return pair;
            }

            internal Matrix Interpolate(float interpolation)
            {
                float t = Math.Max(0f, Math.Min(1f, interpolation));
                return TransformMatrix(
                    InterpolateRotation(PreviousRotation, NextRotation, t, Arc),
                    Lerp(PreviousTranslation, NextTranslation, t),
                    Lerp(PreviousScale, NextScale, t));
            }
        }

        // The interpolation-independent half of a slerp: sign, angle and sine of one key pair.
        private struct RotationArc
        {
            internal float NextSign;
            internal bool Spherical;
            internal double Angle, Sine;

            internal static RotationArc Of(TribesQuaternionFloat previous, TribesQuaternionFloat next)
            {
                double cosine = previous.X * next.X +
                    previous.Y * next.Y + previous.Z * next.Z +
                    previous.W * next.W;
                var arc = new RotationArc { NextSign = 1f };
                if (cosine < 0d)
                {
                    cosine = -cosine;
                    arc.NextSign = -1f;
                }
                cosine = Math.Max(-1d, Math.Min(1d, cosine));
                if (1d - cosine > .00001d)
                {
                    arc.Spherical = true;
                    arc.Angle = Math.Acos(cosine);
                    arc.Sine = Math.Sin(arc.Angle);
                }
                return arc;
            }
        }

        private static TribesQuaternionFloat InterpolateRotation(
            TribesQuaternionFloat previous,
            TribesQuaternionFloat next,
            float interpolation, in RotationArc arc)
        {
            float nextSign = arc.NextSign;
            double previousScale;
            double nextScale;
            if (arc.Spherical)
            {
                double angle = arc.Angle;
                double sine = arc.Sine;
                previousScale = Math.Sin(
                    (1d - interpolation) * angle) / sine;
                nextScale = nextSign *
                    Math.Sin(interpolation * angle) / sine;
            }
            else
            {
                previousScale = 1d - interpolation;
                nextScale = nextSign * interpolation;
            }
            return new TribesQuaternionFloat(
                (float)(previousScale * previous.X +
                    nextScale * next.X),
                (float)(previousScale * previous.Y +
                    nextScale * next.Y),
                (float)(previousScale * previous.Z +
                    nextScale * next.Z),
                (float)(previousScale * previous.W +
                    nextScale * next.W));
        }

        private static TribesFloat3 Lerp(
            TribesFloat3 previous,
            TribesFloat3 next,
            float interpolation) => new TribesFloat3(
                previous.X + (next.X - previous.X) * interpolation,
                previous.Y + (next.Y - previous.Y) * interpolation,
                previous.Z + (next.Z - previous.Z) * interpolation);

        private static Matrix TransformMatrix(
            TribesQuaternionFloat rotation,
            TribesFloat3 translation,
            TribesFloat3 scale)
        {
            float xx = rotation.X * rotation.X;
            float yy = rotation.Y * rotation.Y;
            float zz = rotation.Z * rotation.Z;
            float xy = rotation.X * rotation.Y;
            float xz = rotation.X * rotation.Z;
            float yz = rotation.Y * rotation.Z;
            float wx = rotation.W * rotation.X;
            float wy = rotation.W * rotation.Y;
            float wz = rotation.W * rotation.Z;

            // Source renderer transposes the quaternion matrix before T*R*S.
            return new Matrix
            {
                M00 = (1f - 2f * (yy + zz)) * scale.X,
                M01 = (2f * (xy + wz)) * scale.Y,
                M02 = (2f * (xz - wy)) * scale.Z,
                M10 = (2f * (xy - wz)) * scale.X,
                M11 = (1f - 2f * (xx + zz)) * scale.Y,
                M12 = (2f * (yz + wx)) * scale.Z,
                M20 = (2f * (xz + wy)) * scale.X,
                M21 = (2f * (yz - wx)) * scale.Y,
                M22 = (1f - 2f * (xx + yy)) * scale.Z,
                X = translation.X,
                Y = translation.Y,
                Z = translation.Z,
            };
        }

        private static Matrix Multiply(in Matrix left, in Matrix right) =>
            new Matrix
            {
                M00 = left.M00 * right.M00 +
                    left.M01 * right.M10 + left.M02 * right.M20,
                M01 = left.M00 * right.M01 +
                    left.M01 * right.M11 + left.M02 * right.M21,
                M02 = left.M00 * right.M02 +
                    left.M01 * right.M12 + left.M02 * right.M22,
                M10 = left.M10 * right.M00 +
                    left.M11 * right.M10 + left.M12 * right.M20,
                M11 = left.M10 * right.M01 +
                    left.M11 * right.M11 + left.M12 * right.M21,
                M12 = left.M10 * right.M02 +
                    left.M11 * right.M12 + left.M12 * right.M22,
                M20 = left.M20 * right.M00 +
                    left.M21 * right.M10 + left.M22 * right.M20,
                M21 = left.M20 * right.M01 +
                    left.M21 * right.M11 + left.M22 * right.M21,
                M22 = left.M20 * right.M02 +
                    left.M21 * right.M12 + left.M22 * right.M22,
                X = left.M00 * right.X + left.M01 * right.Y +
                    left.M02 * right.Z + left.X,
                Y = left.M10 * right.X + left.M11 * right.Y +
                    left.M12 * right.Z + left.Y,
                Z = left.M20 * right.X + left.M21 * right.Y +
                    left.M22 * right.Z + left.Z,
            };

        private static Matrix ApplyObjectOffset(
            Matrix world,
            TribesFloat3 offset)
        {
            world.X += world.M00 * offset.X + world.M01 * offset.Y +
                world.M02 * offset.Z;
            world.Y += world.M10 * offset.X + world.M11 * offset.Y +
                world.M12 * offset.Z;
            world.Z += world.M20 * offset.X + world.M21 * offset.Y +
                world.M22 * offset.Z;
            return world;
        }

        private static bool IsVisible(
            TribesShapeObject value,
            ObjectSample[] samples,
            int objectIndex)
        {
            byte sample = samples == null
                ? (byte)0
                : samples[objectIndex].Visibility;
            if (sample == TrackedHidden)
                return false;
            if (sample == TrackedVisible)
                return true;
            return (value.Flags & DefaultInvisibleFlag) == 0;
        }

        private static TribesShapeStaticVertex Vertex(
            TribesShapeMeshBlock source,
            Matrix world,
            int firstVertex,
            int vertexIndex,
            int textureIndex,
            int textureOffset,
            TribesFloat3 scale,
            TribesFloat3 origin)
        {
            TribesShapePackedVertex packed =
                source.Vertices[checked(firstVertex + vertexIndex)];
            TribesFloat3 position = TribesShapeMeshBlock.ExpandPosition(
                packed, scale, origin);
            position = Transform(world, position);
            if (!Finite(position.X) || !Finite(position.Y) ||
                !Finite(position.Z))
                throw new OverflowException();
            TribesShapeTextureVertex texture =
                source.TextureVertices[checked(textureOffset + textureIndex)];
            TribesFloat3 normal = TransformNormal(
                world, TribesEncodedNormalV1.Decode(packed.NormalIndex));
            return new TribesShapeStaticVertex(
                position,
                new TribesFloat2(texture.X, texture.Y),
                normal,
                packed.NormalIndex);
        }

        private static TribesShapeStaticVertex Vertex(
            TribesShapeMeshBlock source, in Matrix world, int firstVertex,
            int vertexIndex, int textureIndex, int textureOffset,
            TribesFloat3 scale, TribesFloat3 origin,
            in Matrix normalCofactors, float normalInverse,
            TribesShapeStaticVertex[] vertices, bool[] sampled)
        {
            TribesShapeTextureVertex texture = source.TextureVertices[checked(textureOffset + textureIndex)];
            if (sampled[vertexIndex])
            {
                ref readonly TribesShapeStaticVertex cached = ref vertices[vertexIndex];
                return new TribesShapeStaticVertex(cached.Position,
                    new TribesFloat2(texture.X, texture.Y), cached.Normal, cached.NormalIndex);
            }
            TribesShapePackedVertex packed = source.Vertices[checked(firstVertex + vertexIndex)];
            TribesFloat3 position = Transform(world,
                TribesShapeMeshBlock.ExpandPosition(packed, scale, origin));
            if (!Finite(position.X) || !Finite(position.Y) || !Finite(position.Z))
                throw new OverflowException();
            TribesFloat3 normal = TribesEncodedNormalV1.Decode(packed.NormalIndex);
            normal = Normalize(new TribesFloat3(
                (normalCofactors.M00 * normal.X + normalCofactors.M01 * normal.Y + normalCofactors.M02 * normal.Z) * normalInverse,
                (normalCofactors.M10 * normal.X + normalCofactors.M11 * normal.Y + normalCofactors.M12 * normal.Z) * normalInverse,
                (normalCofactors.M20 * normal.X + normalCofactors.M21 * normal.Y + normalCofactors.M22 * normal.Z) * normalInverse));
            sampled[vertexIndex] = true;
            return vertices[vertexIndex] = new TribesShapeStaticVertex(position,
                new TribesFloat2(texture.X, texture.Y), normal, packed.NormalIndex);
        }

        private static void BuildNormalTransform(in Matrix value, out Matrix cofactors, out float inverse)
        {
            cofactors = new Matrix
            {
                M00 = value.M11 * value.M22 - value.M12 * value.M21,
                M01 = value.M12 * value.M20 - value.M10 * value.M22,
                M02 = value.M10 * value.M21 - value.M11 * value.M20,
                M10 = value.M02 * value.M21 - value.M01 * value.M22,
                M11 = value.M00 * value.M22 - value.M02 * value.M20,
                M12 = value.M01 * value.M20 - value.M00 * value.M21,
                M20 = value.M01 * value.M12 - value.M02 * value.M11,
                M21 = value.M02 * value.M10 - value.M00 * value.M12,
                M22 = value.M00 * value.M11 - value.M01 * value.M10,
            };
            float determinant = value.M00 * cofactors.M00 +
                value.M01 * cofactors.M01 + value.M02 * cofactors.M02;
            if (!Finite(determinant) || Math.Abs(determinant) < 0.000001f)
                throw new OverflowException();
            inverse = 1f / determinant;
        }

        private static TribesFloat3 Transform(in Matrix value, TribesFloat3 point) =>
            new TribesFloat3(
                value.M00 * point.X + value.M01 * point.Y +
                    value.M02 * point.Z + value.X,
                value.M10 * point.X + value.M11 * point.Y +
                    value.M12 * point.Z + value.Y,
                value.M20 * point.X + value.M21 * point.Y +
                    value.M22 * point.Z + value.Z);

        private static TribesFloat3 TransformDirection(
            Matrix value,
            TribesFloat3 direction) =>
            new TribesFloat3(
                value.M00 * direction.X + value.M01 * direction.Y +
                    value.M02 * direction.Z,
                value.M10 * direction.X + value.M11 * direction.Y +
                    value.M12 * direction.Z,
                value.M20 * direction.X + value.M21 * direction.Y +
                    value.M22 * direction.Z);

        private static TribesFloat3 TransformNormal(
            Matrix value,
            TribesFloat3 normal)
        {
            float c00 = value.M11 * value.M22 - value.M12 * value.M21;
            float c01 = value.M12 * value.M20 - value.M10 * value.M22;
            float c02 = value.M10 * value.M21 - value.M11 * value.M20;
            float c10 = value.M02 * value.M21 - value.M01 * value.M22;
            float c11 = value.M00 * value.M22 - value.M02 * value.M20;
            float c12 = value.M01 * value.M20 - value.M00 * value.M21;
            float c20 = value.M01 * value.M12 - value.M02 * value.M11;
            float c21 = value.M02 * value.M10 - value.M00 * value.M12;
            float c22 = value.M00 * value.M11 - value.M01 * value.M10;
            float determinant = value.M00 * c00 + value.M01 * c01 +
                value.M02 * c02;
            if (!Finite(determinant) || Math.Abs(determinant) < 0.000001f)
                throw new OverflowException();
            float inverse = 1f / determinant;
            return Normalize(new TribesFloat3(
                (c00 * normal.X + c01 * normal.Y +
                    c02 * normal.Z) * inverse,
                (c10 * normal.X + c11 * normal.Y +
                    c12 * normal.Z) * inverse,
                (c20 * normal.X + c21 * normal.Y +
                    c22 * normal.Z) * inverse));
        }

        private static TribesFloat3 Normalize(TribesFloat3 value)
        {
            float squared = value.X * value.X + value.Y * value.Y +
                value.Z * value.Z;
            if (!Finite(squared) || squared < 0.000000000001f)
                throw new OverflowException();
            float inverse = 1f / (float)Math.Sqrt(squared);
            TribesFloat3 result = new TribesFloat3(
                value.X * inverse, value.Y * inverse, value.Z * inverse);
            if (!Finite(result.X) || !Finite(result.Y) || !Finite(result.Z))
                throw new OverflowException();
            return result;
        }

        // Not NaN or infinity: the exponent bits are not all ones.
        private static bool Finite(float value) =>
            (BitConverter.SingleToInt32Bits(value) & 0x7F800000) != 0x7F800000;

        private static bool Finite(in Matrix value) =>
            Finite(value.M00) && Finite(value.M01) && Finite(value.M02) &&
            Finite(value.M10) && Finite(value.M11) && Finite(value.M12) &&
            Finite(value.M20) && Finite(value.M21) && Finite(value.M22) &&
            Finite(value.X) && Finite(value.Y) && Finite(value.Z);

        private static bool Fail(
            string path,
            string field,
            string expected,
            string actual,
            out TribesDiagnostic diagnostic,
            TribesDiagnosticCode code = TribesDiagnosticCode.InvalidArgument)
        {
            diagnostic = new TribesDiagnostic(
                code, path ?? string.Empty, 0, field, expected, actual);
            return false;
        }

        private static string Number(long value) =>
            value.ToString(CultureInfo.InvariantCulture);
    }
}
