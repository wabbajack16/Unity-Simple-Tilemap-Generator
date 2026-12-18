using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

public class ChunkManager
{
    private NoiseGenerator noiseGenerator;  // 噪声生成
    private TerrainTileResolver tileResolver;   // 瓦片切分
    private TileTransitionGenerator transitionGenerator;    // 过渡瓦片生成
    private TilemapRender renderer; // 瓦片渲染
    private int preGenerateRadius;  // 预生成距离
    private Vector2Int[] Bottomlefttotopright;  // 地图边界
    private int unloadDistance; // 卸载距离
    private readonly int loadChunksPerFrame;
    private readonly int unloadChunksPerFrame;
    private readonly Vector2Int[] preGenerateOffsets;

    private struct ChunkCacheData
    {
        public int startX;
        public int startY;
        public int endX;
        public int endY;
    }
    private TileType[,] baseTileMap;
    private Dictionary<Vector2Int, ChunkCacheData> chunkCacheDict = new();
    private readonly List<Vector2Int> loadQueue = new();
    private readonly List<Vector2Int> unloadQueue = new();
    private int loadQueueIndex;
    private int unloadQueueIndex;

    private Dictionary<Vector2Int, TileBase>[] tileCaches =
    {
        new(),
        new(),
        new()
    };

    private Vector2Int chunkSize;
    private int mapMinX;
    private int mapMinY;
    private Vector2Int currentCenterChunkIndex = new Vector2Int(int.MinValue, int.MinValue);

    public ChunkManager(
        NoiseGenerator noise,
        TerrainTileResolver resolver,
        TileTransitionGenerator transition,
        TilemapRender renderer,
        int preGenerateRadius,
        Vector2Int[] Bottomlefttotopright,
        int unloadDistance,
        int loadCellBudgetPerFrame,
        int unloadCellBudgetPerFrame,
        Vector2Int chunkSize,
        int mapMinX,
        int mapMinY
        )
    {
        noiseGenerator = noise;
        tileResolver = resolver;
        transitionGenerator = transition;
        this.renderer = renderer;
        this.preGenerateRadius = preGenerateRadius;
        this.Bottomlefttotopright = Bottomlefttotopright;
        this.unloadDistance = unloadDistance;
        this.chunkSize = chunkSize;
        this.mapMinX = mapMinX;
        this.mapMinY = mapMinY;

        // 按Chunk面积、预生成半径与卸载距离在初始化时计算一次每帧操作上限
        preGenerateOffsets = BuildPreGenerateOffsets(this.preGenerateRadius);

        int chunkArea = Mathf.Max(1, this.chunkSize.x * this.chunkSize.y);
        int loadBudget = Mathf.Max(1, loadCellBudgetPerFrame);
        int preGenerateCount = preGenerateOffsets.Length;
        loadChunksPerFrame = Mathf.Clamp(loadBudget / chunkArea, 1, preGenerateCount);

        int unloadRangeCount = this.unloadDistance > this.preGenerateRadius
            ? CountDiamondChunks(this.unloadDistance)
            : 0;
        int unloadBudget = Mathf.Max(1, unloadCellBudgetPerFrame);
        unloadChunksPerFrame = unloadRangeCount > 0
            ? Mathf.Clamp(unloadBudget / chunkArea, 1, unloadRangeCount)
            : 0;

        int width = (Bottomlefttotopright[1].x - Bottomlefttotopright[0].x) * chunkSize.x;
        int height = (Bottomlefttotopright[1].y - Bottomlefttotopright[0].y) * chunkSize.y;

        baseTileMap = new TileType[width + 2, height + 2]; // 边缘缓冲，防越界
    }

    private bool WithinLimits(Vector2Int target, Vector2Int minVector, Vector2Int maxVector)
    {
        Func<int, int, int, bool> IsInRange = (x, a, b) =>
        {
            if (a == b)
                return false;
            (a, b) = (a > b) ? (b, a) : (a, b);
            return x >= a && x < b;
        };
        return IsInRange(target.x, minVector.x, maxVector.x) && IsInRange(target.y, minVector.y, maxVector.y);
    }

    private int ToArrayX(int x)
    {
        return x - mapMinX + 1;
    }
    private int ToArrayY(int y)
    {
        return y - mapMinY + 1;
    }

    private static int CountDiamondChunks(int radius)
    {
        radius = Mathf.Max(0, radius);
        return 1 + 2 * radius * (radius + 1);
    }

    private static Vector2Int[] BuildPreGenerateOffsets(int radius)
    {
        radius = Mathf.Max(0, radius);
        var offsets = new List<Vector2Int>(CountDiamondChunks(radius));
        offsets.Add(Vector2Int.zero);

        for (int distance = 1; distance <= radius; distance++)
        {
            for (int x = -distance; x <= distance; x++)
            {
                int y = distance - Mathf.Abs(x);
                offsets.Add(new Vector2Int(x, y));
                if (y != 0)
                    offsets.Add(new Vector2Int(x, -y));
            }
        }

        return offsets.ToArray();
    }

    #region Chunk生成
    public void GenerateChunk(Vector2Int chunkIndex)
    {
        if (!WithinLimits(chunkIndex, Bottomlefttotopright[0], Bottomlefttotopright[1]))
            return;

        if (chunkCacheDict.ContainsKey(chunkIndex))
            return;

        int startX = chunkIndex.x * chunkSize.x;
        int startY = chunkIndex.y * chunkSize.y;

        int endX = startX + chunkSize.x - 1;
        int endY = startY + chunkSize.y - 1;

        // 卸载过的Chunk仍保留在baseTileMap中，复用基础地形时跳过噪声Job
        if (HasMissingBaseTerrain(startX, endX, startY, endY))
            GenerateBaseTerrain(startX, endX, startY, endY);

        FillGroundCache(startX, endX, startY, endY);

        transitionGenerator.GenerateTransitions(
            baseTileMap,
            tileCaches,
            startX,
            endX,
            startY,
            endY
        );

        renderer.ApplyTiles(tileCaches);

        foreach (var cache in tileCaches)
            cache.Clear();

        chunkCacheDict.Add(chunkIndex, new ChunkCacheData
        {
            startX = startX,
            startY = startY,
            endX = endX,
            endY = endY
        });
    }

    private bool HasMissingBaseTerrain(int startX, int endX, int startY, int endY)
    {
        for (int y = startY; y <= endY; y++)
        {
            for (int x = startX; x <= endX; x++)
            {
                if (baseTileMap[ToArrayX(x), ToArrayY(y)] == TileType.None)
                    return true;
            }
        }

        return false;
    }

    private void GenerateBaseTerrain(int startX, int endX, int startY, int endY)
    {
        using (var noiseArray = noiseGenerator.GenerateNoise(startX, startY))
        {
            for (int y = startY; y <= endY; y++)
            {
                for (int x = startX; x <= endX; x++)
                {
                    int arrayX = ToArrayX(x);
                    int arrayY = ToArrayY(y);
                    if (baseTileMap[arrayX, arrayY] != TileType.None)
                        continue;

                    int localX = x - startX;
                    int localY = y - startY;
                    int index = localY * chunkSize.x + localX;

                    float height = noiseArray[index];
                    baseTileMap[arrayX, arrayY] = tileResolver.GetTileTypeByHeight(height);
                }
            }
        }
    }

    private void FillGroundCache(int startX, int endX, int startY, int endY)
    {
        Vector2Int pos = new Vector2Int(0, 0);
        for (int y = startY; y <= endY; y++)
        {
            pos.y = y;
            for (int x = startX; x <= endX; x++)
            {
                pos.x = x;
                TileType type = baseTileMap[ToArrayX(x), ToArrayY(y)];
                tileCaches[0][pos] = tileResolver.GetTileByType(type);
            }
        }
    }

    /// <summary>
    /// 记录新的Chunk中心并按距离由近到远重建加载队列
    /// </summary>
    public void RequestChunksAround(Vector2Int centerChunkIndex)
    {
        currentCenterChunkIndex = centerChunkIndex;
        RebuildChunkQueues(centerChunkIndex);
    }

    private void RebuildChunkQueues(Vector2Int centerChunkIndex)
    {
        loadQueue.Clear();
        unloadQueue.Clear();
        loadQueueIndex = 0;
        unloadQueueIndex = 0;

        for (int i = 0; i < preGenerateOffsets.Length; i++)
        {
            Vector2Int targetChunkIndex = centerChunkIndex + preGenerateOffsets[i];
            if (WithinLimits(targetChunkIndex, Bottomlefttotopright[0], Bottomlefttotopright[1]) &&
                !chunkCacheDict.ContainsKey(targetChunkIndex))
                loadQueue.Add(targetChunkIndex);
        }

        if (unloadDistance <= preGenerateRadius)
            return;

        foreach (var kvp in chunkCacheDict)
        {
            if (GetChunkDistance(kvp.Key, centerChunkIndex) > unloadDistance)
                unloadQueue.Add(kvp.Key);
        }
    }

    public void SetChunkForUpdate()
    {
        if (Player.Instance != null)
        {
            Vector2Int currentChunkIndex = GetPlayerCurrentChunkIndex();
            if (currentChunkIndex != currentCenterChunkIndex)
            {
                currentCenterChunkIndex = currentChunkIndex;
                RebuildChunkQueues(currentCenterChunkIndex);
            }
        }

        ProcessPendingChunkOperations();
    }

    private void ProcessPendingChunkOperations()
    {
        int loadBudget = loadChunksPerFrame;
        while (loadBudget > 0 && loadQueueIndex < loadQueue.Count)
        {
            Vector2Int chunkIndex = loadQueue[loadQueueIndex++];
            if (chunkCacheDict.ContainsKey(chunkIndex))
                continue;
            if (GetChunkDistance(chunkIndex, currentCenterChunkIndex) > preGenerateRadius)
                continue;

            GenerateChunk(chunkIndex);
            loadBudget--;
        }

        int unloadBudget = unloadChunksPerFrame;
        while (unloadBudget > 0 && unloadQueueIndex < unloadQueue.Count)
        {
            Vector2Int chunkIndex = unloadQueue[unloadQueueIndex++];
            if (!chunkCacheDict.ContainsKey(chunkIndex))
                continue;
            if (GetChunkDistance(chunkIndex, currentCenterChunkIndex) <= unloadDistance)
                continue;

            UnloadChunk(chunkIndex);
            unloadBudget--;
        }
    }

    private Vector2Int GetPlayerCurrentChunkIndex()
    {
        return WorldToChunkIndex(Player.Instance.GetPos());
    }

    public Vector2Int WorldToChunkIndex(Vector2 worldPosition)
    {
        int chunkX = Mathf.FloorToInt(worldPosition.x / chunkSize.x);
        int chunkY = Mathf.FloorToInt(worldPosition.y / chunkSize.y);
        return new Vector2Int(chunkX, chunkY);
    }

    #endregion

    #region chunk卸载

    private static int GetChunkDistance(Vector2Int chunkAIndex, Vector2Int chunkBIndex)
    {
        return Mathf.Abs(chunkAIndex.x - chunkBIndex.x) + Mathf.Abs(chunkAIndex.y - chunkBIndex.y);
    }

    /// <summary>
    /// 卸载指定Chunk
    /// </summary>
    private void UnloadChunk(Vector2Int chunkIndex)
    {
        if (!chunkCacheDict.TryGetValue(chunkIndex, out var cacheData))
            return;

        // 计算Chunk的世界坐标范围
        int startX = cacheData.startX;
        int startY = cacheData.startY;
        int width = cacheData.endX - startX + 1;
        int height = cacheData.endY - startY + 1;

        renderer.CleanChunk(startX, startY, width, height);

        // 从已生成列表中移除
        chunkCacheDict.Remove(chunkIndex);
    }

    #endregion
}
