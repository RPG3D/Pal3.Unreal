// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Algorithm.PathFinding
{
    using System;
    using System.Collections.Generic;

    internal class SearchNode
    {
        public int X { get; set; }

        public int Y { get; set; }

        public bool IsObstacle { get; set; }

        public SearchNode Parent { get; private set; }

        public bool Opened { get; set; }
        public bool Closed { get; set; }

        public float GCost { get; set; } = float.MaxValue;

        public float HCost { get; set; }

        public void SetParent(SearchNode parent, float gCost)
        {
            Parent = parent;
            GCost = gCost;
        }

    }

    /// <summary>
    /// Lazy theta* path finding algorithm.
    /// </summary>
    public static class LazyThetaStarPathFinder
    {
        public static IList<(int x, int y)> FindPath(
            (int x, int y) from,
            (int x, int y) to,
            (int width, int height) gridSize,
            Func<(int x, int y), bool> isObstacle,
            Func<(int x, int y), (int x, int y), int> heuristicFunc)
        {
            SearchNode[,] nodes = new SearchNode[gridSize.width, gridSize.height];

            // Init
            for (int x = 0; x < gridSize.width; x++)
            {
                for (int y = 0; y < gridSize.height; y++)
                {
                    (int x, int y) position = (x, y);
                    var node = new SearchNode()
                    {
                        X = x,
                        Y = y,
                        IsObstacle = isObstacle(position),
                        HCost = heuristicFunc(position, to)
                    };

                    nodes[x, y] = node;
                }
            }

            SearchNode startNode = nodes[from.x, from.y];
            startNode.IsObstacle = false;
            startNode.GCost = 0;

            SearchNode endNode = nodes[to.x, to.y];
            endNode.IsObstacle = false;

            return SearchPath(startNode, endNode, nodes, heuristicFunc);
        }

        private static IList<(int x, int y)> SearchPath(SearchNode startNode,
            SearchNode endNode,
            SearchNode[,] nodes,
            Func<(int x, int y), (int x, int y), int> heuristicFunc)
        {
            // Preserve FIFO order for equal costs so symmetric routes take the same turns.
            var searchQueue = new PriorityQueue<SearchNode, (float Cost, int Order)>();
            int order = 0;
            void Enqueue(SearchNode node)
            {
                searchQueue.Enqueue(node, (node.GCost + node.HCost, order++));
                node.Opened = true;
            }

            Enqueue(startNode);
            while (searchQueue.TryDequeue(out var node, out _))
            {
                if (node != startNode)
                {
                    if (!LineOfSight(node.Parent, node, nodes))
                    {
                        node.SetParent(null, float.MaxValue);

                        List<SearchNode> currentNeighbors = GetNeighbors(node, nodes);
                        for (int i = 0; i < currentNeighbors.Count; i++)
                        {
                            SearchNode neighbor = currentNeighbors[i];
                            if (neighbor.Closed)
                            {
                                float newGCost = neighbor.GCost +
                                             heuristicFunc((neighbor.X, neighbor.Y), (node.X, node.Y));
                                if (newGCost < node.GCost)
                                    node.SetParent(neighbor, newGCost);
                            }
                        }
                    }
                }

                if (node == endNode) break;

                node.Closed = true;
                foreach (var neighbor in GetNeighbors(node, nodes))
                {
                    if (neighbor.Closed) continue;
                    float oldGCost = neighbor.GCost;
                    ComputeCost(node, neighbor, startNode, heuristicFunc);
                    if (!neighbor.Opened && neighbor.GCost < oldGCost)
                        Enqueue(neighbor);
                }
            }

            List<(int x, int y)> path = new();
            SearchNode lastNode = GetNode(endNode.X, endNode.Y, nodes);
            while (lastNode != null)
            {
                path.Add((lastNode.X, lastNode.Y));
                lastNode = lastNode.Parent;
            }

            path.Reverse();
            return path;
        }

        private static bool IsPositionInsideGrid(int x, int y, SearchNode[,] nodes)
        {
            return (x >= 0 && x < nodes.GetLength(0) && y >= 0 && y < nodes.GetLength(1));
        }

        private static SearchNode GetNode(int x, int y, SearchNode[,] nodes)
        {
            return IsPositionInsideGrid(x, y, nodes) ? nodes[x, y] : null;
        }

        private static void ComputeCost(SearchNode currentNode,
            SearchNode nextNode,
            SearchNode startNode,
            Func<(int x, int y), (int x, int y), int> heuristicFunc)
        {
            SearchNode parent = (currentNode.X == startNode.X && currentNode.Y == startNode.Y)  ?
                startNode : currentNode.Parent;

            float gCost = parent.GCost + heuristicFunc((parent.X, parent.Y), (nextNode.X, nextNode.Y));
            if (gCost < nextNode.GCost)
            {
                nextNode.SetParent(parent, gCost);
            }
        }

        private static List<SearchNode> GetNeighbors(SearchNode node, SearchNode[,] nodes)
        {
            List<SearchNode> result = new List<SearchNode>();
            (int x, int y) position = (node.X, node.Y);

            bool left = TryAddNode(position, -1, 0, result, nodes);
            bool right = TryAddNode(position, 1, 0, result, nodes);
            bool top = TryAddNode(position, 0, 1, result, nodes);
            bool bottom = TryAddNode(position, 0, -1, result, nodes);

            if (left || top) TryAddNode(position, -1, 1, result, nodes);
            if (left || bottom) TryAddNode(position, -1, -1, result, nodes);
            if (right || bottom) TryAddNode(position, 1, -1, result, nodes);
            if (right || top) TryAddNode(position, 1, 1, result, nodes);

            return result;
        }

        private static bool TryAddNode((int x, int y) curtPosition,
            int dx,
            int dy,
            List<SearchNode> result,
            SearchNode[,] nodes)
        {
            SearchNode node = GetNode(curtPosition.x + dx, curtPosition.y + dy, nodes);

            if (node is {IsObstacle: false})
            {
                result.Add(node);
                return true;
            }

            return false;
        }

        private static bool LineOfSight(SearchNode start, SearchNode end, SearchNode[,] nodes)
        {
            int x0 = start.X;
            int y0 = start.Y;
            int x1 = end.X;
            int y1 = end.Y;

            int dx = Math.Abs(x1 - x0);
            int dy = Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;

            while (true)
            {
                if (x0 == x1 && y0 == y1)
                {
                    return true;
                }

                SearchNode node = GetNode(x0, y0, nodes);
                if (node is {IsObstacle: true})
                {
                    return false;
                }

                int e2 = 2 * err;
                if (e2 > -dy)
                {
                    err -= dy;
                    x0 += sx;
                }

                if (e2 < dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }
    }
}