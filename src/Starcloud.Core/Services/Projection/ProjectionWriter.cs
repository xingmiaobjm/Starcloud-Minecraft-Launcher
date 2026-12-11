// 投影写入与转换：元数据回写（.litematic）、现代格式互转。
//
// 可互转的格式调色板都是 blockstate 字符串、坐标都是整数格：
//   · .litematic  —— Litematica（Regions → BlockStatePalette + BlockStates）
//   · .nbt        —— 结构方块结构（size + palette + blocks）
//   · .schem      —— Sponge V2（Palette + varint BlockData；同时兼容 V3 的嵌套 Blocks）
// 转换是"解包 → 重排 → 重打包"，不涉及方块 ID 映射表，所以可靠。
// .schematic 是数字 ID 旧格式，没有可靠的映射表，只读不转（与解析器保持一致）。

using System.Text;

namespace Starcloud.Core.Services.Projection;

public static class ProjectionWriter
{
    /// <summary>
    /// 统一网格：调色板索引 0 固定为空气，其余按 blockstate 字符串排序；
    /// Cells 按 Y → Z → X 排列，与结构方块 / Sponge / Litematica 的索引顺序一致。
    /// </summary>
    private sealed record BlockGrid(
        int SizeX, int SizeY, int SizeZ,
        List<string> Palette,
        int[] Cells,
        int DataVersion,
        string Name,
        string Author,
        string Description);

    /// <summary>
    /// 回写 .litematic 的元数据（Name / Author / Description）。
    /// 其余标签原样保留——解析成 NBT 树后只改三个字段，不重建结构。
    /// </summary>
    public static void UpdateLitematicMetadata(string path, string name, string author, string description)
    {
        var root = Nbt.ReadFile(path);
        if (root.Get("Regions") is not NbtCompound)
            throw new InvalidOperationException("这不是 .litematic 投影文件（缺少 Regions）");
        var meta = root.GetCompound("Metadata") ?? new NbtCompound { Name = "Metadata" };
        meta.Set(new NbtString { Name = "Name", Value = name });
        meta.Set(new NbtString { Name = "Author", Value = author });
        meta.Set(new NbtString { Name = "Description", Value = description });
        meta.Set(new NbtLong { Name = "TimeModified", Value = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        root.Set(meta);
        Nbt.WriteFile(path, root);
    }

    /// <summary>.litematic → 结构方块 .nbt：多区域按包围盒合并，只输出非空气方块。</summary>
    public static string LitematicToStructureNbt(string sourcePath, string destPath)
    {
        var grid = LoadLitematicGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteStructureNbt(destPath, grid);
        return destPath;
    }

    /// <summary>结构 .nbt → .litematic：单区域、位置 (0,0,0)，调色板含空气（索引 0）。</summary>
    public static string StructureNbtToLitematic(string sourcePath, string destPath)
    {
        var grid = LoadStructureGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteLitematic(destPath, grid);
        return destPath;
    }

    /// <summary>.litematic → Sponge V2 .schem。</summary>
    public static string LitematicToSpongeSchem(string sourcePath, string destPath)
    {
        var grid = LoadLitematicGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteSpongeSchem(destPath, grid);
        return destPath;
    }

    /// <summary>结构 .nbt → Sponge V2 .schem。</summary>
    public static string StructureNbtToSpongeSchem(string sourcePath, string destPath)
    {
        var grid = LoadStructureGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteSpongeSchem(destPath, grid);
        return destPath;
    }

    /// <summary>Sponge .schem（V2/V3）→ .litematic。</summary>
    public static string SpongeSchemToLitematic(string sourcePath, string destPath)
    {
        var grid = LoadSpongeGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteLitematic(destPath, grid);
        return destPath;
    }

    /// <summary>Sponge .schem（V2/V3）→ 结构 .nbt。</summary>
    public static string SpongeSchemToStructureNbt(string sourcePath, string destPath)
    {
        var grid = LoadSpongeGrid(Nbt.ReadFile(sourcePath), Path.GetFileNameWithoutExtension(sourcePath));
        WriteStructureNbt(destPath, grid);
        return destPath;
    }

    // ── 读取：三种格式 → 统一网格 ──

    private static BlockGrid LoadLitematicGrid(NbtCompound root, string fallbackName)
    {
        if (root.GetCompound("Regions") is not { } regions || regions.Items.Count == 0)
            throw new InvalidOperationException("投影里没有区域，无法转换");

        var dataVersion = root.GetInt("MinecraftDataVersion", 0);
        var cells = new Dictionary<(int X, int Y, int Z), string>();

        foreach (var tag in regions.Items)
        {
            if (tag is not NbtCompound region) continue;
            var size = region.GetCompound("Size");
            var pos = region.GetCompound("Position");
            var sx = Math.Abs(size?.GetInt("x", 0) ?? 0);
            var sy = Math.Abs(size?.GetInt("y", 0) ?? 0);
            var sz = Math.Abs(size?.GetInt("z", 0) ?? 0);
            if (sx <= 0 || sy <= 0 || sz <= 0) continue;
            var px = pos?.GetInt("x", 0) ?? 0;
            var py = pos?.GetInt("y", 0) ?? 0;
            var pz = pos?.GetInt("z", 0) ?? 0;

            var palette = ProjectionReader.PaletteNames(region.Get("BlockStatePalette"));
            var bits = ProjectionReader.BitsNeeded(palette.Count);
            var states = ProjectionReader.Unpack(
                (region.Get("BlockStates") as NbtLongArray)?.Value ?? [], bits, sx * sy * sz, dataVersion);

            // Litematica 的坐标是"区域内的最小角"：x/z 递增方向与 Size 正负一致，这里按正方向展开
            var i = 0;
            for (var y = 0; y < sy; y++)
            for (var z = 0; z < sz; z++)
            for (var x = 0; x < sx; x++, i++)
            {
                if (i >= states.Length) break;
                var idx = states[i];
                if (idx < 0 || idx >= palette.Count) continue;
                var id = palette[idx];
                if (ProjectionReader.IsAir(id)) continue;
                cells[(px + x, py + y, pz + z)] = id;
            }
        }

        var meta = root.GetCompound("Metadata");
        var name = meta?.GetString("Name") is { Length: > 0 } n ? n : fallbackName;
        return CreateGrid(cells, dataVersion, name,
            meta?.GetString("Author") ?? "", meta?.GetString("Description") ?? "");
    }

    private static BlockGrid LoadStructureGrid(NbtCompound root, string fallbackName)
    {
        var sizeArr = (root.Get("size") as NbtList)?.Items.OfType<NbtInt>().Select(i => i.Value).ToArray()
                      ?? throw new InvalidOperationException("结构文件缺少 size");
        if (sizeArr.Length < 3) throw new InvalidOperationException("结构 size 不完整");
        var (sx, sy, sz) = (sizeArr[0], sizeArr[1], sizeArr[2]);
        if (sx <= 0 || sy <= 0 || sz <= 0) throw new InvalidOperationException("结构尺寸非法");

        var names = ProjectionReader.PaletteNames(root.Get("palette"));
        if (names.Count == 0) throw new InvalidOperationException("结构文件缺少 palette");
        var (palette, map) = CanonicalPalette(names);
        var volume = CheckedVolume(sx, sy, sz);
        var cells = new int[volume];

        if (root.Get("blocks") is NbtList blocks)
        {
            foreach (var item in blocks.Items)
            {
                if (item is not NbtCompound block) continue;
                var pos = (block.Get("pos") as NbtList)?.Items.OfType<NbtInt>().Select(i => i.Value).ToArray() ?? [];
                if (pos.Length < 3) continue;
                var state = block.GetInt("state", -1);
                if (state < 0 || state >= map.Length) continue;
                var (x, y, z) = (pos[0], pos[1], pos[2]);
                if (x < 0 || y < 0 || z < 0 || x >= sx || y >= sy || z >= sz) continue;
                cells[(y * sz + z) * sx + x] = map[state];
            }
        }
        else if (root.Get("BlockStates") is NbtLongArray packed)
        {
            // 旧版结构（1.13 前）：BlockStates + Palette，与 litematic 同一套解包
            var states = ProjectionReader.Unpack(packed.Value, ProjectionReader.BitsNeeded(names.Count), volume,
                root.GetInt("DataVersion", 0));
            for (var i = 0; i < states.Length; i++)
                if (states[i] >= 0 && states[i] < map.Length) cells[i] = map[states[i]];
        }

        return new BlockGrid(sx, sy, sz, palette, cells, root.GetInt("DataVersion", 0),
            fallbackName, root.GetString("author"), "由 Starcloud 实验室从结构文件转换");
    }

    private static BlockGrid LoadSpongeGrid(NbtCompound root, string fallbackName)
    {
        // Sponge V3 把尺寸与 Blocks 放进 Schematic 子标签；V2 直接在根上。
        var schematic = root.GetCompound("Schematic") ?? root;
        var blocks = schematic.GetCompound("Blocks") ?? schematic;
        var sx = schematic.GetInt("Width");
        var sy = schematic.GetInt("Height");
        var sz = schematic.GetInt("Length");
        if (sx <= 0 || sy <= 0 || sz <= 0) throw new InvalidOperationException("Sponge 投影尺寸非法");

        var indexToName = new Dictionary<int, string>();
        if (blocks.Get("Palette") is NbtCompound paletteTag)
            foreach (var item in paletteTag.Items)
                if (item is NbtInt idx) indexToName[idx.Value] = item.Name;
        if (indexToName.Count == 0) throw new InvalidOperationException("Sponge 投影缺少 Palette");

        var ordered = indexToName.OrderBy(kv => kv.Key).ToList();
        var (palette, map) = CanonicalPalette(ordered.Select(kv => kv.Value).ToList());
        var canonical = new Dictionary<int, int>();
        for (var i = 0; i < ordered.Count; i++) canonical[ordered[i].Key] = map[i];

        var volume = CheckedVolume(sx, sy, sz);
        var cells = new int[volume];
        var data = (blocks.Get("Data") ?? blocks.Get("BlockData")) as NbtByteArray;
        if (data is { Value.Length: > 0 })
        {
            var offset = 0;
            for (var i = 0; i < volume && offset < data.Value.Length; i++)
                cells[i] = canonical.TryGetValue(ReadVarInt(data.Value, ref offset), out var idx) ? idx : 0;
        }

        var author = schematic.GetString("author", root.GetString("author"));
        return new BlockGrid(sx, sy, sz, palette, cells,
            schematic.GetInt("DataVersion", root.GetInt("DataVersion", 0)),
            fallbackName, author, "");
    }

    /// <summary>包围盒（非空气方块）→ 统一网格。</summary>
    private static BlockGrid CreateGrid(
        Dictionary<(int X, int Y, int Z), string> cells, int dataVersion,
        string name, string author, string description)
    {
        if (cells.Count == 0) throw new InvalidOperationException("投影里没有非空气方块，无法转换");

        var minX = cells.Keys.Min(k => k.X);
        var minY = cells.Keys.Min(k => k.Y);
        var minZ = cells.Keys.Min(k => k.Z);
        var maxX = cells.Keys.Max(k => k.X);
        var maxY = cells.Keys.Max(k => k.Y);
        var maxZ = cells.Keys.Max(k => k.Z);
        var sx = maxX - minX + 1;
        var sy = maxY - minY + 1;
        var sz = maxZ - minZ + 1;

        var (palette, _) = CanonicalPalette(cells.Values.ToList());
        var index = palette.Select((name, i) => (name, i))
            .ToDictionary(pair => pair.name, pair => pair.i, StringComparer.Ordinal);
        var grid = new int[CheckedVolume(sx, sy, sz)];
        foreach (var pair in cells)
            grid[((pair.Key.Y - minY) * sz + (pair.Key.Z - minZ)) * sx + (pair.Key.X - minX)] = index[pair.Value];
        return new BlockGrid(sx, sy, sz, palette, grid, dataVersion, name, author, description);
    }

    /// <summary>把任意名称表规范化为 [空气, 排序后的非空气]；map 是原索引 → 规范索引。</summary>
    private static (List<string> Palette, int[] Map) CanonicalPalette(IReadOnlyList<string> names)
    {
        var nonAir = names.Where(name => !ProjectionReader.IsAir(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var palette = new List<string>(nonAir.Count + 1) { "minecraft:air" };
        palette.AddRange(nonAir);
        var index = palette.Select((name, i) => (name, i))
            .ToDictionary(pair => pair.name, pair => pair.i, StringComparer.Ordinal);
        var map = new int[names.Count];
        for (var i = 0; i < names.Count; i++)
            map[i] = index.TryGetValue(names[i], out var canonical) ? canonical : 0;
        return (palette, map);
    }

    private static int CheckedVolume(int sx, int sy, int sz)
    {
        var volume = (long)sx * sy * sz;
        if (volume <= 0 || volume > int.MaxValue)
            throw new InvalidOperationException("投影体积过大，无法转换");
        return (int)volume;
    }

    private static int ReadVarInt(byte[] data, ref int offset)
    {
        var value = 0;
        var shift = 0;
        while (offset < data.Length)
        {
            var b = data[offset++];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
            if (shift > 28) break;
        }
        return value;
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            stream.WriteByte(b);
        } while (value != 0);
    }

    // ── 写出：统一网格 → 三种格式 ──

    private static void WriteStructureNbt(string destPath, BlockGrid grid)
    {
        // 结构格式的调色板不含空气：规范调色板第 1 项起正好是非空气，索引直接减一。
        var paletteList = grid.Palette.Skip(1).ToList();
        var blocks = new NbtList { Name = "blocks", ItemType = Nbt.TagCompound };
        for (var y = 0; y < grid.SizeY; y++)
        for (var z = 0; z < grid.SizeZ; z++)
        for (var x = 0; x < grid.SizeX; x++)
        {
            var state = grid.Cells[(y * grid.SizeZ + z) * grid.SizeX + x];
            if (state <= 0) continue;
            var block = new NbtCompound();
            block.Items.Add(new NbtList
            {
                Name = "pos",
                ItemType = Nbt.TagInt,
                Items =
                [
                    new NbtInt { Value = x },
                    new NbtInt { Value = y },
                    new NbtInt { Value = z },
                ],
            });
            block.Items.Add(new NbtInt { Name = "state", Value = state - 1 });
            blocks.Items.Add(block);
        }

        var outRoot = new NbtCompound();
        outRoot.Items.Add(new NbtInt { Name = "DataVersion", Value = grid.DataVersion > 0 ? grid.DataVersion : 3953 });
        outRoot.Items.Add(new NbtList
        {
            Name = "size",
            ItemType = Nbt.TagInt,
            Items =
            [
                new NbtInt { Value = grid.SizeX },
                new NbtInt { Value = grid.SizeY },
                new NbtInt { Value = grid.SizeZ },
            ],
        });
        outRoot.Items.Add(new NbtList
        {
            Name = "palette",
            ItemType = Nbt.TagCompound,
            Items = paletteList.Select(BlockStateTag).Cast<NbtTag>().ToList(),
        });
        outRoot.Items.Add(blocks);
        outRoot.Items.Add(new NbtList { Name = "entities", ItemType = Nbt.TagCompound });
        if (grid.Author.Length > 0) outRoot.Items.Add(new NbtString { Name = "author", Value = grid.Author });

        Nbt.WriteFile(destPath, outRoot);
    }

    private static void WriteLitematic(string destPath, BlockGrid grid)
    {
        var bits = ProjectionReader.BitsNeeded(grid.Palette.Count);
        var packed = ProjectionReader.Pack(grid.Cells, bits);
        var nonAir = grid.Cells.Count(v => v != 0);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var region = new NbtCompound { Name = "Main" };
        region.Items.Add(new NbtCompound
        {
            Name = "Position",
            Items = [new NbtInt { Name = "x", Value = 0 }, new NbtInt { Name = "y", Value = 0 }, new NbtInt { Name = "z", Value = 0 }],
        });
        region.Items.Add(new NbtCompound
        {
            Name = "Size",
            Items = [new NbtInt { Name = "x", Value = grid.SizeX }, new NbtInt { Name = "y", Value = grid.SizeY }, new NbtInt { Name = "z", Value = grid.SizeZ }],
        });
        region.Items.Add(new NbtList
        {
            Name = "BlockStatePalette",
            ItemType = Nbt.TagCompound,
            Items = grid.Palette.Select(BlockStateTag).Cast<NbtTag>().ToList(),
        });
        region.Items.Add(new NbtLongArray { Name = "BlockStates", Value = packed });
        region.Items.Add(new NbtList { Name = "Entities", ItemType = Nbt.TagCompound });
        region.Items.Add(new NbtList { Name = "TileEntities", ItemType = Nbt.TagCompound });
        region.Items.Add(new NbtList { Name = "PendingBlockTicks", ItemType = Nbt.TagCompound });
        region.Items.Add(new NbtList { Name = "PendingFluidTicks", ItemType = Nbt.TagCompound });

        var metadata = new NbtCompound { Name = "Metadata" };
        metadata.Items.Add(new NbtString { Name = "Name", Value = grid.Name });
        metadata.Items.Add(new NbtString { Name = "Author", Value = grid.Author });
        metadata.Items.Add(new NbtString { Name = "Description", Value = grid.Description });
        metadata.Items.Add(new NbtInt { Name = "RegionCount", Value = 1 });
        metadata.Items.Add(new NbtInt { Name = "TotalBlocks", Value = nonAir });
        metadata.Items.Add(new NbtInt { Name = "TotalVolume", Value = grid.SizeX * grid.SizeY * grid.SizeZ });
        metadata.Items.Add(new NbtCompound
        {
            Name = "EnclosingSize",
            Items =
            [
                new NbtInt { Name = "x", Value = grid.SizeX },
                new NbtInt { Name = "y", Value = grid.SizeY },
                new NbtInt { Name = "z", Value = grid.SizeZ },
            ],
        });
        metadata.Items.Add(new NbtLong { Name = "TimeCreated", Value = now });
        metadata.Items.Add(new NbtLong { Name = "TimeModified", Value = now });

        var outRoot = new NbtCompound();
        outRoot.Items.Add(new NbtInt { Name = "MinecraftDataVersion", Value = grid.DataVersion > 0 ? grid.DataVersion : 3953 });
        outRoot.Items.Add(new NbtInt { Name = "Version", Value = 6 });
        outRoot.Items.Add(metadata);
        var regions = new NbtCompound { Name = "Regions" };
        regions.Items.Add(region);
        outRoot.Items.Add(regions);

        Nbt.WriteFile(destPath, outRoot);
    }

    private static void WriteSpongeSchem(string destPath, BlockGrid grid)
    {
        if (grid.SizeX > short.MaxValue || grid.SizeY > short.MaxValue || grid.SizeZ > short.MaxValue)
            throw new InvalidOperationException("Sponge V2 的单轴尺寸不能超过 32767");

        var palette = new NbtCompound { Name = "Palette" };
        for (var i = 0; i < grid.Palette.Count; i++)
            palette.Items.Add(new NbtInt { Name = grid.Palette[i], Value = i });

        using var buffer = new MemoryStream();
        foreach (var cell in grid.Cells) WriteVarInt(buffer, cell);

        var metadata = new NbtCompound { Name = "Metadata" };
        metadata.Items.Add(new NbtString { Name = "Name", Value = grid.Name });
        if (grid.Author.Length > 0) metadata.Items.Add(new NbtString { Name = "Author", Value = grid.Author });
        if (grid.Description.Length > 0) metadata.Items.Add(new NbtString { Name = "Description", Value = grid.Description });

        var root = new NbtCompound();
        root.Items.Add(new NbtInt { Name = "Version", Value = 2 });
        root.Items.Add(new NbtInt { Name = "DataVersion", Value = grid.DataVersion > 0 ? grid.DataVersion : 3953 });
        root.Items.Add(new NbtShort { Name = "Width", Value = (short)grid.SizeX });
        root.Items.Add(new NbtShort { Name = "Height", Value = (short)grid.SizeY });
        root.Items.Add(new NbtShort { Name = "Length", Value = (short)grid.SizeZ });
        root.Items.Add(new NbtIntArray { Name = "Offset", Value = [0, 0, 0] });
        root.Items.Add(new NbtInt { Name = "PaletteMax", Value = grid.Palette.Count });
        root.Items.Add(palette);
        root.Items.Add(new NbtByteArray { Name = "BlockData", Value = buffer.ToArray() });
        root.Items.Add(new NbtList { Name = "BlockEntities", ItemType = Nbt.TagCompound });
        root.Items.Add(metadata);

        Nbt.WriteFile(destPath, root);
    }

    /// <summary>blockstate 字符串 → 结构/litematic 的调色板条目（"minecraft:oak_log[axis=y]" 拆出属性）</summary>
    private static NbtCompound BlockStateTag(string blockState)
    {
        var compound = new NbtCompound();
        var bracket = blockState.IndexOf('[');
        if (bracket < 0)
        {
            compound.Items.Add(new NbtString { Name = "Name", Value = blockState });
            return compound;
        }
        compound.Items.Add(new NbtString { Name = "Name", Value = blockState[..bracket] });
        var props = new NbtCompound { Name = "Properties" };
        var inner = blockState[(bracket + 1)..].TrimEnd(']');
        foreach (var pair in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            props.Items.Add(new NbtString { Name = pair[..eq], Value = pair[(eq + 1)..] });
        }
        compound.Items.Add(props);
        return compound;
    }
}
