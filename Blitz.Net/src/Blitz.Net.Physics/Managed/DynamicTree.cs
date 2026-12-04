using System.Numerics;

namespace Blitz.Net.Physics;

/// <summary>Callback for <see cref="DynamicTree.Query{T}"/>. A struct implementation avoids delegate allocations.</summary>
internal interface ITreeQueryCallback
{
    /// <summary>Return false to stop the query.</summary>
    bool QueryCallback(int proxyId);
}

/// <summary>Callback for <see cref="DynamicTree.RayCast{T}"/>.</summary>
internal interface ITreeRayCastCallback
{
    /// <summary>Return -1 to ignore the proxy, 0 to stop, a fraction to clip the ray, or maxFraction to continue.</summary>
    float RayCastCallback(Vector2 p1, Vector2 p2, float maxFraction, int proxyId);
}

/// <summary>
/// Box2D's dynamic AABB tree: a balanced binary bounding-volume hierarchy of "fat" AABBs. Used both as
/// the broad phase (only moved proxies are re-queried each step) and to accelerate scene queries.
/// Static bodies are inserted once and never cost anything again, so thousands of tilemap rectangles
/// are fine. Node storage is a pooled array; no allocations after warm-up.
/// </summary>
internal sealed class DynamicTree
{
    private const int Null = -1;

    private struct TreeNode
    {
        public Aabb Box;
        public int UserData;
        public int Parent; // or Next when free
        public int Child1, Child2;
        public int Height; // leaf = 0, free = -1
        public readonly bool IsLeaf => Child1 == Null;
    }

    private TreeNode[] _nodes;
    private int _root = Null, _nodeCount, _freeList;
    private int[] _stack = new int[256];

    /// <summary>Fat AABB margin added around each proxy.</summary>
    public float Margin { get; set; } = 10f;
    /// <summary>Predictive extension along displacement.</summary>
    public float DisplacementMultiplier { get; set; } = 2f;

    public DynamicTree(int capacity = 64)
    {
        _nodes = new TreeNode[capacity];
        BuildFreeList(0);
    }

    private void BuildFreeList(int from)
    {
        for (int i = from; i < _nodes.Length - 1; i++) { _nodes[i].Parent = i + 1; _nodes[i].Height = -1; }
        _nodes[^1].Parent = Null; _nodes[^1].Height = -1;
        _freeList = from;
    }

    private int AllocateNode()
    {
        if (_freeList == Null)
        {
            int old = _nodes.Length;
            Array.Resize(ref _nodes, old * 2);
            BuildFreeList(old);
        }
        int id = _freeList;
        _freeList = _nodes[id].Parent;
        ref var n = ref _nodes[id];
        n.Parent = Null; n.Child1 = Null; n.Child2 = Null; n.Height = 0; n.UserData = -1;
        _nodeCount++;
        return id;
    }

    private void FreeNode(int id)
    {
        _nodes[id].Parent = _freeList;
        _nodes[id].Height = -1;
        _freeList = id;
        _nodeCount--;
    }

    public ref readonly Aabb GetFatAabb(int proxyId) => ref _nodes[proxyId].Box;
    public int GetUserData(int proxyId) => _nodes[proxyId].UserData;

    public int CreateProxy(in Aabb aabb, int userData)
    {
        int id = AllocateNode();
        var r = new Vector2(Margin);
        _nodes[id].Box = new Aabb(aabb.Min - r, aabb.Max + r);
        _nodes[id].UserData = userData;
        _nodes[id].Height = 0;
        InsertLeaf(id);
        return id;
    }

    public void DestroyProxy(int proxyId)
    {
        RemoveLeaf(proxyId);
        FreeNode(proxyId);
    }

    /// <summary>Re-inserts the proxy if <paramref name="aabb"/> left its fat AABB. Returns true when moved.</summary>
    public bool MoveProxy(int proxyId, in Aabb aabb, Vector2 displacement)
    {
        var r = new Vector2(Margin);
        var fat = new Aabb(aabb.Min - r, aabb.Max + r);
        var d = DisplacementMultiplier * displacement;
        if (d.X < 0) fat.Min.X += d.X; else fat.Max.X += d.X;
        if (d.Y < 0) fat.Min.Y += d.Y; else fat.Max.Y += d.Y;

        ref readonly var tree = ref _nodes[proxyId].Box;
        if (tree.Contains(aabb))
        {
            // Still inside; but if the fat box is far too large (fast body slowed down) shrink it.
            var huge = new Aabb(fat.Min - 4 * r, fat.Max + 4 * r);
            if (huge.Contains(tree)) return false;
        }
        RemoveLeaf(proxyId);
        _nodes[proxyId].Box = fat;
        InsertLeaf(proxyId);
        return true;
    }

    private void InsertLeaf(int leaf)
    {
        if (_root == Null) { _root = leaf; _nodes[leaf].Parent = Null; return; }
        var leafBox = _nodes[leaf].Box;
        int index = _root;
        while (!_nodes[index].IsLeaf)
        {
            int child1 = _nodes[index].Child1, child2 = _nodes[index].Child2;
            float area = _nodes[index].Box.Perimeter;
            var combined = Aabb.Combine(_nodes[index].Box, leafBox);
            float combinedArea = combined.Perimeter;
            float cost = 2f * combinedArea;
            float inheritance = 2f * (combinedArea - area);
            float cost1 = ChildCost(child1, leafBox, inheritance);
            float cost2 = ChildCost(child2, leafBox, inheritance);
            if (cost < cost1 && cost < cost2) break;
            index = cost1 < cost2 ? child1 : child2;
        }
        int sibling = index;
        int oldParent = _nodes[sibling].Parent;
        int newParent = AllocateNode();
        _nodes[newParent].Parent = oldParent;
        _nodes[newParent].Box = Aabb.Combine(leafBox, _nodes[sibling].Box);
        _nodes[newParent].Height = _nodes[sibling].Height + 1;
        if (oldParent != Null)
        {
            if (_nodes[oldParent].Child1 == sibling) _nodes[oldParent].Child1 = newParent;
            else _nodes[oldParent].Child2 = newParent;
        }
        else _root = newParent;
        _nodes[newParent].Child1 = sibling;
        _nodes[newParent].Child2 = leaf;
        _nodes[sibling].Parent = newParent;
        _nodes[leaf].Parent = newParent;
        FixUpwards(_nodes[leaf].Parent);
    }

    private float ChildCost(int child, in Aabb leafBox, float inheritance)
    {
        var box = Aabb.Combine(leafBox, _nodes[child].Box);
        return _nodes[child].IsLeaf ? box.Perimeter + inheritance : box.Perimeter - _nodes[child].Box.Perimeter + inheritance;
    }

    private void FixUpwards(int index)
    {
        while (index != Null)
        {
            index = Balance(index);
            int c1 = _nodes[index].Child1, c2 = _nodes[index].Child2;
            _nodes[index].Height = 1 + Math.Max(_nodes[c1].Height, _nodes[c2].Height);
            _nodes[index].Box = Aabb.Combine(_nodes[c1].Box, _nodes[c2].Box);
            index = _nodes[index].Parent;
        }
    }

    private void RemoveLeaf(int leaf)
    {
        if (leaf == _root) { _root = Null; return; }
        int parent = _nodes[leaf].Parent;
        int grand = _nodes[parent].Parent;
        int sibling = _nodes[parent].Child1 == leaf ? _nodes[parent].Child2 : _nodes[parent].Child1;
        if (grand != Null)
        {
            if (_nodes[grand].Child1 == parent) _nodes[grand].Child1 = sibling;
            else _nodes[grand].Child2 = sibling;
            _nodes[sibling].Parent = grand;
            FreeNode(parent);
            FixUpwards(grand);
        }
        else
        {
            _root = sibling;
            _nodes[sibling].Parent = Null;
            FreeNode(parent);
        }
    }

    /// <summary>AVL-style rotation keeping the tree balanced (port of b2DynamicTree::Balance).</summary>
    private int Balance(int iA)
    {
        ref var A = ref _nodes[iA];
        if (A.IsLeaf || A.Height < 2) return iA;
        int iB = A.Child1, iC = A.Child2;
        ref var B = ref _nodes[iB];
        ref var C = ref _nodes[iC];
        int balance = C.Height - B.Height;

        if (balance > 1)
        {
            int iF = C.Child1, iG = C.Child2;
            ref var F = ref _nodes[iF];
            ref var G = ref _nodes[iG];
            C.Child1 = iA;
            C.Parent = A.Parent;
            A.Parent = iC;
            if (C.Parent != Null)
            {
                if (_nodes[C.Parent].Child1 == iA) _nodes[C.Parent].Child1 = iC;
                else _nodes[C.Parent].Child2 = iC;
            }
            else _root = iC;

            if (F.Height > G.Height)
            {
                C.Child2 = iF; A.Child2 = iG; G.Parent = iA;
                A.Box = Aabb.Combine(B.Box, G.Box); C.Box = Aabb.Combine(A.Box, F.Box);
                A.Height = 1 + Math.Max(B.Height, G.Height); C.Height = 1 + Math.Max(A.Height, F.Height);
            }
            else
            {
                C.Child2 = iG; A.Child2 = iF; F.Parent = iA;
                A.Box = Aabb.Combine(B.Box, F.Box); C.Box = Aabb.Combine(A.Box, G.Box);
                A.Height = 1 + Math.Max(B.Height, F.Height); C.Height = 1 + Math.Max(A.Height, G.Height);
            }
            return iC;
        }
        if (balance < -1)
        {
            int iD = B.Child1, iE = B.Child2;
            ref var D = ref _nodes[iD];
            ref var E = ref _nodes[iE];
            B.Child1 = iA;
            B.Parent = A.Parent;
            A.Parent = iB;
            if (B.Parent != Null)
            {
                if (_nodes[B.Parent].Child1 == iA) _nodes[B.Parent].Child1 = iB;
                else _nodes[B.Parent].Child2 = iB;
            }
            else _root = iB;

            if (D.Height > E.Height)
            {
                B.Child2 = iD; A.Child1 = iE; E.Parent = iA;
                A.Box = Aabb.Combine(C.Box, E.Box); B.Box = Aabb.Combine(A.Box, D.Box);
                A.Height = 1 + Math.Max(C.Height, E.Height); B.Height = 1 + Math.Max(A.Height, D.Height);
            }
            else
            {
                B.Child2 = iE; A.Child1 = iD; D.Parent = iA;
                A.Box = Aabb.Combine(C.Box, D.Box); B.Box = Aabb.Combine(A.Box, E.Box);
                A.Height = 1 + Math.Max(C.Height, D.Height); B.Height = 1 + Math.Max(A.Height, E.Height);
            }
            return iB;
        }
        return iA;
    }

    private void Push(ref int sp, int v)
    {
        if (sp == _stack.Length) Array.Resize(ref _stack, _stack.Length * 2);
        _stack[sp++] = v;
    }

    /// <summary>Reports every proxy whose fat AABB overlaps <paramref name="aabb"/>.</summary>
    public void Query<T>(in Aabb aabb, ref T callback) where T : struct, ITreeQueryCallback
    {
        if (_root == Null) return;
        int sp = 0;
        Push(ref sp, _root);
        while (sp > 0)
        {
            int id = _stack[--sp];
            ref readonly var node = ref _nodes[id];
            if (!node.Box.Overlaps(aabb)) continue;
            if (node.IsLeaf)
            {
                if (!callback.QueryCallback(id)) return;
            }
            else
            {
                Push(ref sp, node.Child1);
                Push(ref sp, node.Child2);
            }
        }
    }

    /// <summary>Ray cast against proxies (port of b2DynamicTree::RayCast).</summary>
    public void RayCast<T>(Vector2 p1, Vector2 p2, float maxFraction, ref T callback) where T : struct, ITreeRayCastCallback
    {
        if (_root == Null) return;
        var r = p2 - p1;
        if (r.LengthSquared() <= 0) return;
        r = Vector2.Normalize(r);
        var v = new Vector2(-r.Y, r.X); // cross(1, r)
        var absV = Vector2.Abs(v);

        var t = p1 + maxFraction * (p2 - p1);
        var segment = new Aabb(Vector2.Min(p1, t), Vector2.Max(p1, t));
        int sp = 0;
        Push(ref sp, _root);
        while (sp > 0)
        {
            int id = _stack[--sp];
            ref readonly var node = ref _nodes[id];
            if (!node.Box.Overlaps(segment)) continue;
            var c = node.Box.Center; var h = node.Box.Extents;
            float separation = MathF.Abs(Vector2.Dot(v, p1 - c)) - Vector2.Dot(absV, h);
            if (separation > 0) continue;
            if (node.IsLeaf)
            {
                float value = callback.RayCastCallback(p1, p2, maxFraction, id);
                if (value == 0) return;
                if (value > 0)
                {
                    maxFraction = value;
                    t = p1 + maxFraction * (p2 - p1);
                    segment = new Aabb(Vector2.Min(p1, t), Vector2.Max(p1, t));
                }
            }
            else
            {
                Push(ref sp, node.Child1);
                Push(ref sp, node.Child2);
            }
        }
    }
}
