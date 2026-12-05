// Shared source (runtime + generator): netstandard2.0-safe.
using System.Collections.Generic;

namespace Blitz.Net.VisualScripting
{
    /// <summary>How a node takes part in execution.</summary>
    public enum VsNodeKind : byte
    {
        /// <summary>An entry point (OnReady, OnUpdate...): exec outputs only.</summary>
        Event,
        /// <summary>Runs when an exec link reaches it (has exec pins).</summary>
        Impure,
        /// <summary>No exec pins: evaluated on demand, before the impure node that reads it.</summary>
        Pure,
        /// <summary>Impure node that can suspend the flow and resume on a later frame (delay, wait).</summary>
        Latent,
        /// <summary>The entry of a function graph.</summary>
        FunctionEntry,
        /// <summary>Ends a function and sets its outputs.</summary>
        FunctionReturn,
    }

    /// <summary>When an event node fires.</summary>
    public enum VsEventKind : byte
    {
        /// <summary>Not an event.</summary>
        None,
        /// <summary>Once, when the script node is ready.</summary>
        Ready,
        /// <summary>Every frame (the node's body may decide not to fire, e.g. input and timer events).</summary>
        Update,
        /// <summary>Every fixed step.</summary>
        FixedUpdate,
        /// <summary>When raised by name (signals, physics adapters).</summary>
        External,
    }

    /// <summary>Pin direction.</summary>
    public enum VsPinDir : byte
    {
        /// <summary>Input.</summary>
        In,
        /// <summary>Output.</summary>
        Out,
    }

    /// <summary>One pin of a node signature.</summary>
    public sealed class VsPinSpec
    {
        /// <summary>Creates a pin.</summary>
        public VsPinSpec(string name, VsPinDir dir, VsType type, string? @default = null, string? label = null)
        {
            Name = name; Dir = dir; Type = type; Default = @default; Label = label;
        }

        /// <summary>Pin name (unique per direction on the node).</summary>
        public string Name { get; }
        /// <summary>Direction.</summary>
        public VsPinDir Dir { get; }
        /// <summary>Type (<see cref="VsType.Exec"/> for flow pins).</summary>
        public VsType Type { get; }
        /// <summary>Literal used when an input is unconnected and has no literal of its own; <see cref="VsLiteral.Self"/> for "self".</summary>
        public string? Default { get; }
        /// <summary>Display label (defaults to the name).</summary>
        public string? Label { get; }
        /// <summary>An unconnected input without a literal is a validation error.</summary>
        public bool Required { get; set; }
        /// <summary>True for exec pins.</summary>
        public bool IsExec => Type.IsExec;
        /// <summary>Label or name.</summary>
        public string DisplayName => Label ?? Name;
    }

    /// <summary>The resolved pins and behaviour of one node instance (pins may depend on its properties and on the document).</summary>
    public sealed class VsNodeSignature
    {
        /// <summary>Creates a signature.</summary>
        public VsNodeSignature(string typeId, string title, string category, VsNodeKind kind)
        {
            TypeId = typeId; Title = title; Category = category; Kind = kind;
        }

        /// <summary>Type id.</summary>
        public string TypeId { get; }
        /// <summary>Title shown on the node.</summary>
        public string Title { get; set; }
        /// <summary>Menu category.</summary>
        public string Category { get; }
        /// <summary>Execution role.</summary>
        public VsNodeKind Kind { get; }
        /// <summary>Event timing for <see cref="VsNodeKind.Event"/> nodes.</summary>
        public VsEventKind EventKind { get; set; }
        /// <summary>Key of <see cref="VsEventKind.External"/> events (for example <c>signal:open</c>).</summary>
        public string? EventKey { get; set; }
        /// <summary>Per-instance state slots the node needs (loop counters, gate flags...).</summary>
        public int StateSize { get; set; }
        /// <summary>Pins in display order.</summary>
        public List<VsPinSpec> Pins { get; } = new List<VsPinSpec>();

        /// <summary>True for nodes without exec pins.</summary>
        public bool IsPure => Kind == VsNodeKind.Pure;

        /// <summary>Adds an exec input.</summary>
        public VsNodeSignature ExecIn(string name = "exec", string? label = null) { Pins.Add(new VsPinSpec(name, VsPinDir.In, VsType.Exec, null, label)); return this; }
        /// <summary>Adds an exec output.</summary>
        public VsNodeSignature ExecOut(string name = "then", string? label = null) { Pins.Add(new VsPinSpec(name, VsPinDir.Out, VsType.Exec, null, label)); return this; }
        /// <summary>Adds a data input.</summary>
        public VsNodeSignature In(string name, VsType type, string? @default = null, bool required = false, string? label = null)
        {
            Pins.Add(new VsPinSpec(name, VsPinDir.In, type, @default, label) { Required = required });
            return this;
        }
        /// <summary>Adds a data output.</summary>
        public VsNodeSignature Out(string name, VsType type, string? label = null) { Pins.Add(new VsPinSpec(name, VsPinDir.Out, type, null, label)); return this; }

        /// <summary>Finds a pin by name and direction.</summary>
        public VsPinSpec? Find(string name, VsPinDir dir)
        {
            foreach (var p in Pins) if (p.Dir == dir && p.Name == name) return p;
            return null;
        }

        /// <summary>Index of a pin among the pins of the same direction and exec-ness (the index ops use).</summary>
        public int IndexOf(string name, VsPinDir dir, bool exec)
        {
            int i = 0;
            foreach (var p in Pins)
            {
                if (p.Dir != dir || p.IsExec != exec) continue;
                if (p.Name == name) return i;
                i++;
            }
            return -1;
        }

        /// <summary>Pins of one direction and exec-ness, in order.</summary>
        public List<VsPinSpec> Select(VsPinDir dir, bool exec)
        {
            var list = new List<VsPinSpec>();
            foreach (var p in Pins) if (p.Dir == dir && p.IsExec == exec) list.Add(p);
            return list;
        }
    }

    /// <summary>Menu entry of a node type.</summary>
    public sealed class VsNodeInfo
    {
        /// <summary>Creates an entry.</summary>
        public VsNodeInfo(string typeId, string title, string category, string description, VsNodeKind kind, string? extension = null)
        {
            TypeId = typeId; Title = title; Category = category; Description = description; Kind = kind; Extension = extension;
        }
        /// <summary>Type id.</summary>
        public string TypeId { get; }
        /// <summary>Title.</summary>
        public string Title { get; }
        /// <summary>Category (Events, Flow, Math...).</summary>
        public string Category { get; }
        /// <summary>One-line description.</summary>
        public string Description { get; }
        /// <summary>Kind.</summary>
        public VsNodeKind Kind { get; }
        /// <summary>Optional extension that must be registered for the node to be available (for example "physics").</summary>
        public string? Extension { get; }
        /// <summary>Default properties for a new node of this type, or null.</summary>
        public Dictionary<string, string>? DefaultProps { get; set; }
    }

    /// <summary>What a signature builder may look at: the document and the graph the node lives in.</summary>
    public sealed class VsSignatureContext
    {
        /// <summary>Creates a context.</summary>
        public VsSignatureContext(VsDocument document, VsFunctionDef? function) { Document = document; Function = function; }
        /// <summary>The document.</summary>
        public VsDocument Document { get; }
        /// <summary>The function whose graph holds the node, or null for the event graph.</summary>
        public VsFunctionDef? Function { get; }
    }

    /// <summary>Resolves node signatures. The runtime registry (built-ins + custom nodes) and the generator (built-ins) implement it.</summary>
    public interface IVsSignatureProvider
    {
        /// <summary>The signature of <paramref name="node"/>, or null when its type is unknown.</summary>
        VsNodeSignature? GetSignature(VsNodeDef node, VsSignatureContext context);
    }
}
