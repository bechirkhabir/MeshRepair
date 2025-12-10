using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

class Program
{
    // Simple undirected edge type for dictionaries / sets
    struct Edge : IEquatable<Edge>
    {
        public int V0;
        public int V1;

        public Edge(int a, int b)
        {
            if (a < b)
            {
                V0 = a;
                V1 = b;
            }
            else
            {
                V0 = b;
                V1 = a;
            }
        }

        public bool Equals(Edge other)
        {
            return V0 == other.V0 && V1 == other.V1;
        }

        public override bool Equals(object obj)
        {
            if (!(obj is Edge)) return false;
            return Equals((Edge)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return V0 * 397 ^ V1;
            }
        }
    }

    static void Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("Usage: MeshComponents.exe <input.mesh>");
            return;
        }

        string input = args[0];

        Console.WriteLine("| Reading mesh: " + input);
        List<double[]> verts;
        List<int[]> tris;
        ReadMeditMesh(input, out verts, out tris);

        if (verts.Count == 0 || tris.Count == 0)
        {
            Console.WriteLine("Mesh is empty or invalid.");
            return;
        }

        Console.WriteLine("| Vertices: " + verts.Count + ", Triangles: " + tris.Count);

        // 1) Build edges and triangle adjacency
        Dictionary<Edge, List<int>> edgeToTris;
        Dictionary<Edge, int> edgeUseCount;
        BuildEdges(tris, out edgeToTris, out edgeUseCount);

        List<int>[] triNeighbors = BuildTriangleAdjacency(tris.Count, edgeToTris);
        List<List<int>> components = FindTriangleComponents(triNeighbors);

        Console.WriteLine("| Triangle components: " + components.Count);

        // 2) Build boundary-edge graph and extract boundary loops
        List<List<int>> allLoops = FindBoundaryLoops(edgeUseCount);

        Console.WriteLine("| Boundary loops found: " + allLoops.Count);

        // 3) Assign loops to components (based on which tris / vertices they touch)
        int totalHoles = 0;
        int closedComponents = 0;

        // Precompute vertex-sets per component
        List<HashSet<int>> compVertexSets = new List<HashSet<int>>();
        for (int ci = 0; ci < components.Count; ci++)
        {
            HashSet<int> vs = new HashSet<int>();
            foreach (int ti in components[ci])
            {
                int[] t = tris[ti];
                vs.Add(t[0]);
                vs.Add(t[1]);
                vs.Add(t[2]);
            }
            compVertexSets.Add(vs);
        }

        // For each component, collect its loops and classify outer vs holes
        for (int ci = 0; ci < components.Count; ci++)
        {
            HashSet<int> compVerts = compVertexSets[ci];

            // Collect loops whose vertices are (mostly) inside this component
            List<List<int>> compLoops = new List<List<int>>();
            foreach (var loop in allLoops)
            {
                bool anyInside = false;
                bool allInside = true;
                for (int k = 0; k < loop.Count; k++)
                {
                    int v = loop[k];
                    if (compVerts.Contains(v)) anyInside = true;
                    else allInside = false;
                }

                // Strict: require all vertices of loop in this component
                if (allInside && anyInside)
                    compLoops.Add(loop);
            }

            // Count boundary edges = sum loop edges
            int boundaryEdges = 0;
            foreach (var loop in compLoops)
                boundaryEdges += loop.Count;

            bool isClosed = (compLoops.Count == 0);
            if (isClosed) closedComponents++;

            // Classify holes: longest loop = outer, others = holes
            int holesForComp = 0;
            if (compLoops.Count > 1)
            {
                // compute perimeters, pick the largest as outer
                double maxLen = -1.0;
                int outerIdx = -1;
                for (int i = 0; i < compLoops.Count; i++)
                {
                    double len = LoopPerimeter(compLoops[i], verts);
                    if (len > maxLen)
                    {
                        maxLen = len;
                        outerIdx = i;
                    }
                }
                // Remaining loops are holes
                holesForComp = compLoops.Count - 1;
            }
            else
            {
                holesForComp = 0;
            }

            totalHoles += holesForComp;

            Console.WriteLine(
                "  - Component " + ci +
                ": tris=" + components[ci].Count +
                ", boundary_loops=" + compLoops.Count +
                ", boundary_edges=" + boundaryEdges +
                ", holes=" + holesForComp +
                ", " + (isClosed ? "CLOSED" : "OPEN")
            );
        }

        Console.WriteLine();
        Console.WriteLine("| Total holes (all components, all inner loops): " + totalHoles);
        Console.WriteLine("| Closed components (no boundary loops): " + closedComponents);
    }

    // --------------------------------------------------------
    // Read MEDIT .mesh (Vertices + Triangles)
    // --------------------------------------------------------
    static void ReadMeditMesh(string file, out List<double[]> verts, out List<int[]> tris)
    {
        verts = new List<double[]>();
        tris = new List<int[]>();

        string[] lines = File.ReadAllLines(file);
        int i = 0;
        string section = "";

        while (i < lines.Length)
        {
            string raw = lines[i];
            string line = StripComment(raw).Trim();

            if (line.Length == 0)
            {
                i++;
                continue;
            }

            if (IsAlphaStart(line))
            {
                section = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];

                // Vertices
                if (section.Equals("Vertices", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    if (i >= lines.Length) break;
                    int nVerts = int.Parse(StripComment(lines[i]).Trim(), CultureInfo.InvariantCulture);
                    i++;
                    for (int v = 0; v < nVerts && i < lines.Length; v++, i++)
                    {
                        string[] toks = Split(StripComment(lines[i]));
                        if (toks.Length < 3) continue;

                        double x = double.Parse(toks[0], CultureInfo.InvariantCulture);
                        double y = double.Parse(toks[1], CultureInfo.InvariantCulture);
                        double z = double.Parse(toks[2], CultureInfo.InvariantCulture);
                        verts.Add(new double[] { x, y, z });
                    }
                    continue;
                }

                // Triangles
                if (section.Equals("Triangles", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    if (i >= lines.Length) break;
                    int nTri = int.Parse(StripComment(lines[i]).Trim(), CultureInfo.InvariantCulture);
                    i++;
                    for (int t = 0; t < nTri && i < lines.Length; t++, i++)
                    {
                        string[] toks = Split(StripComment(lines[i]));
                        if (toks.Length < 3) continue;

                        int a = int.Parse(toks[0], CultureInfo.InvariantCulture) - 1;
                        int b = int.Parse(toks[1], CultureInfo.InvariantCulture) - 1;
                        int c = int.Parse(toks[2], CultureInfo.InvariantCulture) - 1;
                        tris.Add(new int[] { a, b, c });
                    }
                    continue;
                }
            }

            i++;
        }
    }

    static string StripComment(string line)
    {
        int idx = line.IndexOf('#');
        if (idx >= 0) return line.Substring(0, idx);
        return line;
    }

    static string[] Split(string s)
    {
        return s.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
    }

    static bool IsAlphaStart(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        char c = s[0];
        return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }

    // --------------------------------------------------------
    // Build edges: Edge -> triangles + use count
    // --------------------------------------------------------
    static void BuildEdges(
        List<int[]> tris,
        out Dictionary<Edge, List<int>> edgeToTris,
        out Dictionary<Edge, int> edgeUseCount)
    {
        edgeToTris = new Dictionary<Edge, List<int>>();
        edgeUseCount = new Dictionary<Edge, int>();

        for (int ti = 0; ti < tris.Count; ti++)
        {
            int[] t = tris[ti];
            AddEdge(edgeToTris, edgeUseCount, t[0], t[1], ti);
            AddEdge(edgeToTris, edgeUseCount, t[1], t[2], ti);
            AddEdge(edgeToTris, edgeUseCount, t[2], t[0], ti);
        }
    }

    static void AddEdge(
        Dictionary<Edge, List<int>> edgeToTris,
        Dictionary<Edge, int> edgeUseCount,
        int a, int b, int triIndex)
    {
        Edge e = new Edge(a, b);

        List<int> list;
        if (!edgeToTris.TryGetValue(e, out list))
        {
            list = new List<int>();
            edgeToTris[e] = list;
        }
        list.Add(triIndex);

        int count;
        if (!edgeUseCount.TryGetValue(e, out count))
            edgeUseCount[e] = 1;
        else
            edgeUseCount[e] = count + 1;
    }

    // --------------------------------------------------------
    // Triangle adjacency via shared edges
    // --------------------------------------------------------
    static List<int>[] BuildTriangleAdjacency(int triCount, Dictionary<Edge, List<int>> edgeToTris)
    {
        List<int>[] neigh = new List<int>[triCount];
        for (int i = 0; i < triCount; i++)
            neigh[i] = new List<int>();

        foreach (var kv in edgeToTris)
        {
            List<int> list = kv.Value;
            if (list.Count < 2) continue;

            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    int t1 = list[i];
                    int t2 = list[j];
                    if (!neigh[t1].Contains(t2)) neigh[t1].Add(t2);
                    if (!neigh[t2].Contains(t1)) neigh[t2].Add(t1);
                }
            }
        }

        return neigh;
    }

    // --------------------------------------------------------
    // Connected components in triangle graph
    // --------------------------------------------------------
    static List<List<int>> FindTriangleComponents(List<int>[] neigh)
    {
        int n = neigh.Length;
        bool[] visited = new bool[n];
        List<List<int>> comps = new List<List<int>>();

        for (int i = 0; i < n; i++)
        {
            if (visited[i]) continue;

            List<int> comp = new List<int>();
            Queue<int> q = new Queue<int>();
            visited[i] = true;
            q.Enqueue(i);

            while (q.Count > 0)
            {
                int t = q.Dequeue();
                comp.Add(t);

                List<int> nb = neigh[t];
                for (int k = 0; k < nb.Count; k++)
                {
                    int u = nb[k];
                    if (!visited[u])
                    {
                        visited[u] = true;
                        q.Enqueue(u);
                    }
                }
            }

            comps.Add(comp);
        }

        return comps;
    }

    // --------------------------------------------------------
    // Build boundary loops (like the paper: decompose edge set into circuits)
    // --------------------------------------------------------
    static List<List<int>> FindBoundaryLoops(Dictionary<Edge, int> edgeUseCount)
    {
        // boundary edges = edges used exactly once
        HashSet<Edge> boundaryEdges = new HashSet<Edge>();
        foreach (var kv in edgeUseCount)
        {
            if (kv.Value == 1)
                boundaryEdges.Add(kv.Key);
        }

        // Build vertex adjacency from boundary edges
        Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
        foreach (Edge e in boundaryEdges)
        {
            int a = e.V0;
            int b = e.V1;

            List<int> list;
            if (!adj.TryGetValue(a, out list))
            {
                list = new List<int>();
                adj[a] = list;
            }
            list.Add(b);

            if (!adj.TryGetValue(b, out list))
            {
                list = new List<int>();
                adj[b] = list;
            }
            list.Add(a);
        }

        List<List<int>> loops = new List<List<int>>();
        HashSet<Edge> used = new HashSet<Edge>();

        foreach (Edge eStart in boundaryEdges)
        {
            if (used.Contains(eStart)) continue;

            // Start a new loop from this edge
            int v0 = eStart.V0;
            int v1 = eStart.V1;

            List<int> loop = new List<int>();
            loop.Add(v0);

            int prev = v0;
            int curr = v1;
            used.Add(eStart);

            while (true)
            {
                loop.Add(curr);

                List<int> neigh;
                if (!adj.TryGetValue(curr, out neigh) || neigh.Count == 0)
                {
                    // open chain, not a closed loop; stop
                    break;
                }

                int next = -1;
                for (int i = 0; i < neigh.Count; i++)
                {
                    int cand = neigh[i];
                    if (cand == prev) continue;

                    Edge candidateEdge = new Edge(curr, cand);
                    if (boundaryEdges.Contains(candidateEdge) && !used.Contains(candidateEdge))
                    {
                        next = cand;
                        used.Add(candidateEdge);
                        break;
                    }
                }

                if (next == -1)
                {
                    // either we are back at start or stuck
                    if (curr == v0) { }
                    break;
                }

                prev = curr;
                curr = next;

                if (curr == v0)
                {
                    // closed loop
                    break;
                }
            }

            if (loop.Count > 2 && loop[0] == loop[loop.Count - 1])
            {
                // remove duplicate last vertex; keep simple vertex list
                loop.RemoveAt(loop.Count - 1);
            }

            if (loop.Count > 2)
                loops.Add(loop);
        }

        return loops;
    }

    // --------------------------------------------------------
    // Perimeter of a boundary loop (used to choose "main" boundary)
    // --------------------------------------------------------
    static double LoopPerimeter(List<int> loop, List<double[]> verts)
    {
        double len = 0.0;
        int n = loop.Count;
        for (int i = 0; i < n; i++)
        {
            int a = loop[i];
            int b = loop[(i + 1) % n];
            double[] pa = verts[a];
            double[] pb = verts[b];
            double dx = pa[0] - pb[0];
            double dy = pa[1] - pb[1];
            double dz = pa[2] - pb[2];
            len += Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return len;
    }
}
