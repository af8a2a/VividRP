using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// Plain C# model of the "vivid-frame-capture" format, version 1. Kept free of UnityEngine /
// UnityEditor so the offline checks in Tests~/FrameCaptureChecks can compile it directly.
// Contract: e:/blog/src/lib/frame-capture/types.ts (consumer: the blog Frame Debugger viewer).
namespace VividRP.Editor.FrameCapture
{
    internal static class FrameCaptureFormat
    {
        internal const string Format = "vivid-frame-capture";
        internal const int Version = 1;
    }

    internal sealed class FrameCaptureDocument
    {
        internal string Title;
        internal string Description;
        internal string CapturedAt;
        internal FrameCaptureSource Source = new FrameCaptureSource();
        internal double? FrameGpuMs;
        internal readonly List<FrameCaptureResource> Resources = new List<FrameCaptureResource>();
        internal readonly List<FrameCapturePass> Passes = new List<FrameCapturePass>();

        internal string ToJson()
        {
            var w = new FrameCaptureJsonWriter();
            w.BeginObject();
            w.Property("format", FrameCaptureFormat.Format);
            w.Property("version", FrameCaptureFormat.Version);
            w.OptionalProperty("title", Title);
            w.OptionalProperty("description", Description);
            w.Property("capturedAt", CapturedAt ?? string.Empty);
            w.Name("source");
            Source.Write(w);
            w.OptionalProperty("frameGpuMs", FrameGpuMs);
            w.Name("resources");
            w.BeginArray();
            foreach (var resource in Resources)
                resource.Write(w);
            w.EndArray();
            w.Name("passes");
            w.BeginArray();
            foreach (var pass in Passes)
                pass.Write(w);
            w.EndArray();
            w.EndObject();
            return w.ToString();
        }
    }

    internal sealed class FrameCaptureSource
    {
        internal string Pipeline = "VividRP";
        internal string PipelineVersion;
        internal string UnityVersion;
        internal string GraphicsApi;
        internal string Graph;
        internal string Scene;
        internal string Camera = string.Empty;
        internal int Width;
        internal int Height;

        internal void Write(FrameCaptureJsonWriter w)
        {
            w.BeginObject();
            w.Property("pipeline", Pipeline ?? "VividRP");
            w.OptionalProperty("pipelineVersion", PipelineVersion);
            w.OptionalProperty("unityVersion", UnityVersion);
            w.OptionalProperty("graphicsApi", GraphicsApi);
            w.OptionalProperty("graph", Graph);
            w.OptionalProperty("scene", Scene);
            w.Property("camera", Camera ?? string.Empty);
            w.Property("width", Width);
            w.Property("height", Height);
            w.EndObject();
        }
    }

    internal static class FrameCaptureResourceKind
    {
        internal const string Texture = "texture";
        internal const string Buffer = "buffer";
        internal const string RenderList = "renderList";
        internal const string AccelerationStructure = "accelerationStructure";
    }

    internal sealed class FrameCaptureResource
    {
        internal string Id;
        internal string Name;
        internal string Kind;
        internal int? Width;
        internal int? Height;
        internal int? Depth;
        internal string Dimension;
        internal string Format;
        internal int? MipCount;
        internal int? MsaaSamples;
        internal int? Count;
        internal int? Stride;
        internal bool? Imported;
        internal bool? History;

        internal void Write(FrameCaptureJsonWriter w)
        {
            w.BeginObject();
            w.Property("id", Id);
            w.Property("name", Name ?? Id);
            w.Property("kind", Kind);
            w.OptionalProperty("width", Width);
            w.OptionalProperty("height", Height);
            w.OptionalProperty("depth", Depth);
            w.OptionalProperty("dimension", Dimension);
            w.OptionalProperty("format", Format);
            w.OptionalProperty("mipCount", MipCount);
            w.OptionalProperty("msaaSamples", MsaaSamples);
            w.OptionalProperty("count", Count);
            w.OptionalProperty("stride", Stride);
            w.OptionalProperty("imported", Imported);
            w.OptionalProperty("history", History);
            w.EndObject();
        }
    }

    internal static class FrameCapturePassType
    {
        internal const string Raster = "raster";
        internal const string Compute = "compute";
        internal const string Unsafe = "unsafe";
        internal const string Graph = "graph";
    }

    internal sealed class FrameCapturePass
    {
        internal int Index;
        internal string Name;
        internal string Type;
        internal string Group;
        internal bool Active;
        internal bool? Culled;
        internal bool? AsyncCompute;
        internal double? GpuMs;
        internal readonly List<string> Reads = new List<string>();
        internal readonly List<string> Writes = new List<string>();
        internal readonly List<FrameCaptureSnapshot> Snapshots = new List<FrameCaptureSnapshot>();
        internal string PassType;
        internal readonly List<string> Notes = new List<string>();

        internal void AddNote(string note)
        {
            if (!string.IsNullOrEmpty(note))
                Notes.Add(note);
        }

        internal void Write(FrameCaptureJsonWriter w)
        {
            w.BeginObject();
            w.Property("index", Index);
            w.Property("name", Name ?? string.Empty);
            w.Property("type", Type);
            w.OptionalProperty("group", Group);
            w.Property("active", Active);
            w.OptionalProperty("culled", Culled);
            w.OptionalProperty("asyncCompute", AsyncCompute);
            w.OptionalProperty("gpuMs", GpuMs);
            w.Name("reads");
            w.StringArray(Reads);
            w.Name("writes");
            w.StringArray(Writes);
            w.Name("snapshots");
            w.BeginArray();
            foreach (var snapshot in Snapshots)
            {
                if (snapshot.IsComplete)
                    snapshot.Write(w);
            }
            w.EndArray();
            w.OptionalProperty("passType", PassType);
            if (Notes.Count > 0)
                w.Property("notes", string.Join(" ", Notes));
            w.EndObject();
        }
    }

    internal static class FrameCaptureEncodingName
    {
        internal const string Srgb8 = "srgb8";
        internal const string Linear = "linear";
        internal const string Rgbe = "rgbe";
    }

    internal sealed class FrameCaptureSnapshot
    {
        internal string Resource;
        internal string Image;
        internal int Width;
        internal int Height;
        internal string Encoding;
        internal float[] Scale;
        internal float[] Bias;
        internal int? Channels;
        internal bool? IsDepth;
        internal bool? TopDown;
        internal float[] Min;
        internal float[] Max;

        /// <summary>Only snapshots whose PNG was written are serialized.</summary>
        internal bool IsComplete => !string.IsNullOrEmpty(Image) && !string.IsNullOrEmpty(Encoding);

        internal void Write(FrameCaptureJsonWriter w)
        {
            w.BeginObject();
            w.Property("resource", Resource);
            w.Property("image", Image);
            w.Property("width", Width);
            w.Property("height", Height);
            w.Property("encoding", Encoding);
            w.OptionalVector4("scale", Scale);
            w.OptionalVector4("bias", Bias);
            w.OptionalProperty("channels", Channels);
            w.OptionalProperty("isDepth", IsDepth);
            w.OptionalProperty("topDown", TopDown);
            w.OptionalVector4("min", Min);
            w.OptionalVector4("max", Max);
            w.EndObject();
        }
    }

    /// <summary>Pass group names derived from where the pass is defined.</summary>
    internal static class FrameCaptureGroupNames
    {
        /// <summary>
        /// "Packages/x/Runtime/RenderPass/Core/Volumetric/A.cs" -> "Core/Volumetric";
        /// other runtime folders keep their path below Runtime/ ("SubSystem/GPUDriven").
        /// </summary>
        internal static string FromScriptPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return null;
            var path = assetPath.Replace('\\', '/');
            var slash = path.LastIndexOf('/');
            if (slash < 0)
                return null;
            var folder = path.Substring(0, slash) + "/";
            foreach (var root in new[] { "/Runtime/RenderPass/", "/Runtime/" })
            {
                var at = folder.IndexOf(root, StringComparison.Ordinal);
                if (at < 0)
                    continue;
                var rest = folder.Substring(at + root.Length).Trim('/');
                return rest.Length > 0 ? rest : null;
            }

            return null;
        }

        /// <summary>"VividRP.Runtime.RenderPass.Core.Sigma" -> "RenderPass/Core/Sigma"; other namespaces -> null.</summary>
        internal static string FromNamespace(string ns)
        {
            const string prefix = "VividRP.Runtime.";
            if (string.IsNullOrEmpty(ns) || !ns.StartsWith(prefix, StringComparison.Ordinal))
                return null;
            var rest = ns.Substring(prefix.Length);
            return rest.Length > 0 ? rest.Replace('.', '/') : null;
        }
    }

    /// <summary>Minimal JSON writer: optional members are omitted instead of written as null.</summary>
    internal sealed class FrameCaptureJsonWriter
    {
        private readonly StringBuilder m_Builder = new StringBuilder(64 * 1024);
        private readonly Stack<bool> m_HasMember = new Stack<bool>();
        private int m_Depth;
        private bool m_AfterName;

        public override string ToString() => m_Builder.ToString();

        internal void BeginObject() => Open('{');
        internal void EndObject() => Close('}');
        internal void BeginArray() => Open('[');
        internal void EndArray() => Close(']');

        internal void Name(string name)
        {
            Separator();
            WriteString(name);
            m_Builder.Append(": ");
            m_AfterName = true;
        }

        internal void Property(string name, string value) { Name(name); Value(value); }
        internal void Property(string name, int value) { Name(name); Value(value); }
        internal void Property(string name, bool value) { Name(name); Value(value); }
        internal void Property(string name, double value) { Name(name); Value(value); }

        internal void OptionalProperty(string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) Property(name, value);
        }

        internal void OptionalProperty(string name, int? value)
        {
            if (value.HasValue) Property(name, value.Value);
        }

        internal void OptionalProperty(string name, bool? value)
        {
            if (value.HasValue) Property(name, value.Value);
        }

        internal void OptionalProperty(string name, double? value)
        {
            if (value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value))
                Property(name, value.Value);
        }

        internal void OptionalVector4(string name, float[] values)
        {
            if (values == null || values.Length != 4)
                return;
            Name(name);
            BeginArray();
            for (var i = 0; i < 4; i++)
                Value(values[i]);
            EndArray();
        }

        internal void StringArray(IReadOnlyList<string> values)
        {
            BeginArray();
            for (var i = 0; i < values.Count; i++)
                Value(values[i]);
            EndArray();
        }

        internal void Value(string value)
        {
            Separator();
            if (value == null) m_Builder.Append("null");
            else WriteString(value);
        }

        internal void Value(int value)
        {
            Separator();
            m_Builder.Append(value.ToString(CultureInfo.InvariantCulture));
        }

        internal void Value(bool value)
        {
            Separator();
            m_Builder.Append(value ? "true" : "false");
        }

        internal void Value(double value)
        {
            Separator();
            // JSON has no NaN/Infinity; callers sanitize, this is a last-resort guard.
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
            m_Builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        internal void Value(float value)
        {
            Separator();
            if (float.IsNaN(value) || float.IsInfinity(value)) value = 0;
            m_Builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private void Open(char token)
        {
            Separator();
            m_Builder.Append(token);
            m_HasMember.Push(false);
            m_Depth++;
        }

        private void Close(char token)
        {
            var hadMembers = m_HasMember.Pop();
            m_Depth--;
            if (hadMembers)
                NewLine();
            m_Builder.Append(token);
        }

        private void Separator()
        {
            if (m_AfterName)
            {
                m_AfterName = false;
                return;
            }

            if (m_HasMember.Count == 0)
                return;

            if (m_HasMember.Peek())
                m_Builder.Append(',');
            else
            {
                m_HasMember.Pop();
                m_HasMember.Push(true);
            }

            NewLine();
        }

        private void NewLine()
        {
            m_Builder.Append('\n');
            m_Builder.Append(' ', m_Depth * 2);
        }

        private void WriteString(string value)
        {
            m_Builder.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': m_Builder.Append("\\\""); break;
                    case '\\': m_Builder.Append("\\\\"); break;
                    case '\n': m_Builder.Append("\\n"); break;
                    case '\r': m_Builder.Append("\\r"); break;
                    case '\t': m_Builder.Append("\\t"); break;
                    case '\b': m_Builder.Append("\\b"); break;
                    case '\f': m_Builder.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                            m_Builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            m_Builder.Append(c);
                        break;
                }
            }

            m_Builder.Append('"');
        }
    }
}
