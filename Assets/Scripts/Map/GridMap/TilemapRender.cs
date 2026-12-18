using UnityEngine.Tilemaps;
using System.Collections.Generic;
using UnityEngine;

public class TilemapRender
{
    private const int CHUNK_BORDER = 1;

    private readonly Tilemap ground;
    private readonly Tilemap background;
    private readonly Tilemap transition;
    private readonly TileBase[] emptyChunkTiles;
    private readonly TileBase[] emptyExpandedTiles;
    private readonly Vector3Int[] applyPositions;
    private readonly TileBase[] applyTiles;

    public TilemapRender(
        Tilemap ground,
        Tilemap background,
        Tilemap transition,
        Vector2Int chunkSize)
    {
        this.ground = ground;
        this.background = background;
        this.transition = transition;

        int width = Mathf.Max(1, chunkSize.x);
        int height = Mathf.Max(1, chunkSize.y);
        int expandedWidth = width + CHUNK_BORDER * 2;
        int expandedHeight = height + CHUNK_BORDER * 2;

        emptyChunkTiles = new TileBase[width * height];
        emptyExpandedTiles = new TileBase[expandedWidth * expandedHeight];

        int maxCacheArea = expandedWidth * expandedHeight;
        applyPositions = new Vector3Int[maxCacheArea];
        applyTiles = new TileBase[maxCacheArea];
    }

    /// <summary>
    /// 清除Chunk本体及其过渡层所需的一圈边缘瓦片
    /// </summary>
    public void CleanChunk(int startX, int startY, int width, int height)
    {
        BoundsInt chunkBounds = new BoundsInt(startX, startY, 0, width, height, 1);
        BoundsInt expandedBounds = new BoundsInt(
            startX - CHUNK_BORDER,
            startY - CHUNK_BORDER,
            0,
            width + CHUNK_BORDER * 2,
            height + CHUNK_BORDER * 2,
            1);

        ground?.SetTilesBlock(chunkBounds, emptyChunkTiles);
        background?.SetTilesBlock(expandedBounds, emptyExpandedTiles);
        transition?.SetTilesBlock(expandedBounds, emptyExpandedTiles);
    }

    /// <summary>
    /// caches[0]=ground, caches[1]=transitionBackground, caches[2]=transition
    /// </summary>
    public void ApplyTiles(Dictionary<Vector2Int, TileBase>[] caches)
    {
        if (caches == null || caches.Length < 3)
            return;

        ApplyCacheToTilemap(caches[0], ground);
        ApplyCacheToTilemap(caches[1], background);
        ApplyCacheToTilemap(caches[2], transition);
    }

    private void ApplyCacheToTilemap(Dictionary<Vector2Int, TileBase> cache, Tilemap targetTilemap)
    {
        if (cache == null ||
            cache.Count == 0 ||
            targetTilemap == null)
            return;

        int i = 0;
        Vector3Int lastPosition = default;
        TileBase lastTile = null;
        foreach (var kvp in cache)
        {
            lastPosition = new Vector3Int(kvp.Key.x, kvp.Key.y, 0);
            lastTile = kvp.Value;
            applyPositions[i] = lastPosition;
            applyTiles[i] = lastTile;
            i++;
        }

        PadApplyBuffers(i, lastPosition, lastTile);
        targetTilemap.SetTiles(applyPositions, applyTiles);
    }

    /// <summary>
    /// Tilemap.SetTiles 没有 count 重载，未使用的槽位重复写入最后一项，
    /// 从而在复用成员缓冲时只影响缓存中实际存在的坐标。
    /// </summary>
    private void PadApplyBuffers(int startIndex, Vector3Int lastPosition, TileBase lastTile)
    {
        for (int i = startIndex; i < applyPositions.Length; i++)
        {
            applyPositions[i] = lastPosition;
            applyTiles[i] = lastTile;
        }
    }
}
