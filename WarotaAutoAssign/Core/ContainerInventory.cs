using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 容器种类
    internal enum ContainerKind
    {
        // 玩家随身背包
        Inventory,
        // 世界里的储物箱/储物设施
        StorageBox
    }

    // 一个可操作的容器句柄：保留游戏对象引用，供移动物品时写回
    internal sealed class ContainerRef
    {
        // 稳定标识（刷新后仍可定位同一容器）
        public string Key;

        // 容器种类
        public ContainerKind Kind;

        // 显示名
        public string DisplayName;

        // 所在场景
        public string SceneName;

        // 网格坐标文本
        public string Position;

        // 存档对象
        public object GameData;

        // 背包对象（仅背包）
        public object InventoryObj;

        // 箱子对象（仅储物箱）
        public object BoxObj;

        // 箱子物品数组（仅储物箱）
        public object ItemsArray;

        // 箱子在 storageBoxDataArray 里的下标（远程开箱 API 需要）
        public int BoxIndex;

        // 箱子网格坐标原始 Vector3Int（远程开箱 API 需要）
        public object PosRaw;

        // 场景 id
        public int FieldId;

        // 箱子所属世界 id（来自 StorageBoxLink.WorldId，用于判断是否主角自己的箱子）
        public int WorldId;

        // 是否可读
        public bool Readable = true;

        // 不可读原因
        public string ReadError;

        // 是否为随身背包
        public bool IsInventory
        {
            get { return Kind == ContainerKind.Inventory; }
        }
    }

    // 单个物品堆叠（带槽位索引，移动时需要）
    internal sealed class ContainerStack
    {
        // 槽位索引
        public int Slot;

        // 物品 id
        public int Id;

        // 品质/等级
        public int Rank;

        // 数量
        public int Num;

        // 显示名
        public string Name;
    }

    // 容器读取快照
    internal sealed class ContainerSnapshot
    {
        // 对应的容器
        public ContainerRef Ref;

        // 非空堆叠
        public readonly List<ContainerStack> Stacks = new List<ContainerStack>();

        // 读取错误（为空表示正常）
        public string Error;

        // 总槽位数
        public int SlotCount;

        // 已用槽位数
        public int UsedSlots;

        // 统计某物品在快照里的总量
        public int CountOf(int id, int rank)
        {
            var total = 0;
            foreach (var stack in Stacks)
            {
                if (stack.Id == id && stack.Rank == rank)
                {
                    total += stack.Num;
                }
            }

            return total;
        }

        // 剩余空槽数
        public int EmptySlots
        {
            get { return Math.Max(0, SlotCount - UsedSlots); }
        }
    }

    // 全图容器读取：只读，不做任何写入
    internal static class ContainerInventory
    {
        // 读取 GameManager 上的静态参数表
        static object ReadGameManagerStatic(params string[] names)
        {
            var type = GameReflect.FindType("Game.GameManager");
            return type == null ? null : GameReflect.ReadStatic(type, names);
        }

        // 读取存档数据模型
        public static object ReadGameData()
        {
            return ReadGameManagerStatic("GameData", "gameData");
        }

        // 列出所有可操作容器：随身背包固定第一位，其余为存档里的储物箱
        public static List<ContainerRef> ListContainers(out List<string> notes)
        {
            var list = new List<ContainerRef>();
            notes = new List<string>();

            var gameData = ReadGameData();
            if (gameData == null)
            {
                notes.Add("未读到 Game.GameManager.GameData，请先进入存档");
                return list;
            }

            // 随身背包
            var inventory = GameReflect.Read(gameData, "itemInvntory", "ItemInvntory", "itemInventory");
            var invRef = new ContainerRef
            {
                Key = "inv",
                Kind = ContainerKind.Inventory,
                DisplayName = "随身背包",
                SceneName = ContainerScanner.ResolveFieldName(ToInt(GameReflect.Read(gameData, "fieldId", "FieldId"), -1)),
                Position = "-",
                GameData = gameData,
                InventoryObj = inventory
            };

            if (inventory == null)
            {
                invRef.Readable = false;
                invRef.ReadError = "读不到 ItemInvntory 对象";
            }

            list.Add(invRef);

            // 储物箱：IsUsed 不为 false 都纳入，空箱子也可作为存入目标
            var boxes = GameReflect.Read(gameData, "storageBoxDataArray", "StorageBoxDataArray");
            if (boxes == null)
            {
                notes.Add("GameData 上没有 storageBoxDataArray 字段");
                return list;
            }

            var index = 0;
            foreach (var box in GameReflect.Enumerate(boxes))
            {
                var slotIndex = index;

                // 索引先自增，空元素也占位，保证 Key 在两次扫描间稳定
                index++;

                if (box == null)
                {
                    continue;
                }

                // IsUsed 明确为 false 才跳过，读不到时保持纳入
                var usedObj = GameReflect.Read(box, "IsUsed", "isUsed");
                if (usedObj is bool used && !used)
                {
                    continue;
                }

                var fieldId = ToInt(GameReflect.Read(box, "FieldId", "fieldId"), -1);
                var posRaw = GameReflect.Read(box, "Pos", "pos");
                var pos = FormatGrid(posRaw);
                var fieldName = ContainerScanner.ResolveFieldName(fieldId);
                var itemsRaw = GameReflect.Read(box, "StorageBoxItemDataArray", "storageBoxItemDataArray");

                var boxRef = new ContainerRef
                {
                    Key = "box:" + slotIndex + ":" + fieldId + ":" + pos,
                    Kind = ContainerKind.StorageBox,
                    // 箱名 = 游戏当前语言下的场景名 + 坐标，避免硬编码中文
                    DisplayName = (string.IsNullOrEmpty(fieldName) ? "#" + fieldId : fieldName) + " " + pos,
                    SceneName = fieldName,
                    Position = "(" + pos + ")",
                    GameData = gameData,
                    BoxObj = box,
                    ItemsArray = itemsRaw,
                    FieldId = fieldId,
                    WorldId = ToInt(GameReflect.Read(box, "WorldId", "worldId"), -1),
                    BoxIndex = slotIndex,
                    PosRaw = posRaw
                };

                if (itemsRaw == null)
                {
                    boxRef.Readable = false;
                    boxRef.ReadError = "StorageBoxItemDataArray 未读到";
                }

                list.Add(boxRef);
            }

            // 同名容器追加序号，避免下拉里分不清
            var duplicated = list
                .Where(c => c.Kind == ContainerKind.StorageBox)
                .GroupBy(c => c.DisplayName)
                .Where(g => g.Count() > 1);

            foreach (var group in duplicated)
            {
                var order = 0;
                foreach (var item in group)
                {
                    order++;
                    item.DisplayName = item.DisplayName + " #" + order;
                }
            }

            if (list.Count <= 1)
            {
                notes.Add("没有读到任何已放置的储物箱，请确认建筑已建造");
            }

            return list;
        }

        // 读取一个容器的当前内容
        public static ContainerSnapshot Read(ContainerRef container)
        {
            var snapshot = new ContainerSnapshot { Ref = container };

            if (container == null)
            {
                snapshot.Error = "容器为空";
                return snapshot;
            }

            if (container.Kind == ContainerKind.Inventory)
            {
                ReadInventory(container, snapshot);
                return snapshot;
            }

            ReadStorageBox(container, snapshot);
            return snapshot;
        }

        // 读取随身背包
        static void ReadInventory(ContainerRef container, ContainerSnapshot snapshot)
        {
            var inventory = container.InventoryObj;
            if (inventory == null)
            {
                snapshot.Error = string.IsNullOrEmpty(container.ReadError) ? "背包对象未读到" : container.ReadError;
                return;
            }

            // 背包 Data 是固定 2048 槽数组，必须用 GetNum 限定有效范围
            var validCount = ToInt(InvokeNoArg(inventory, "GetNum"), -1);
            var max = ToInt(GameReflect.Read(inventory, "max", "Max"), -1);

            if (validCount >= 0)
            {
                snapshot.SlotCount = max > 0 ? max : validCount;

                for (var i = 0; i < validCount; i++)
                {
                    AddStack(snapshot, i, InvokeIntArg(inventory, "GetItemData", i));
                }
            }
            else
            {
                // 读不到 GetNum 时退回整数组遍历
                var data = GameReflect.Read(inventory, "Data", "data");
                if (data == null)
                {
                    snapshot.Error = "背包 Data 未读到";
                    return;
                }

                var i = 0;
                foreach (var entry in GameReflect.Enumerate(data))
                {
                    AddStack(snapshot, i, entry);
                    i++;
                }

                snapshot.SlotCount = i;
            }

            snapshot.UsedSlots = snapshot.Stacks.Count;
        }

        // 读取储物箱
        static void ReadStorageBox(ContainerRef container, ContainerSnapshot snapshot)
        {
            var itemsRaw = container.ItemsArray;
            if (itemsRaw == null)
            {
                snapshot.Error = string.IsNullOrEmpty(container.ReadError) ? "箱子物品数组未读到" : container.ReadError;
                return;
            }

            var index = 0;
            foreach (var entry in GameReflect.Enumerate(itemsRaw))
            {
                AddStack(snapshot, index, entry);
                index++;
            }

            snapshot.SlotCount = index;
            snapshot.UsedSlots = snapshot.Stacks.Count;
        }

        // 累加一个非空堆叠
        static void AddStack(ContainerSnapshot snapshot, int slot, object entry)
        {
            if (entry == null)
            {
                return;
            }

            // sItemData / StorageBoxItemData 都是 { Id, Rank, Num }
            var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
            var num = ToInt(GameReflect.Read(entry, "Num", "num"), 0);

            // 空槽位
            if (id <= 0 || num <= 0)
            {
                return;
            }

            snapshot.Stacks.Add(new ContainerStack
            {
                Slot = slot,
                Id = id,
                Rank = ToInt(GameReflect.Read(entry, "Rank", "rank"), 0),
                Num = num,
                Name = ContainerScanner.ResolveItemName(id)
            });
        }

        // 把 Vector3Int 网格坐标格式化成 "x,y,z"
        static string FormatGrid(object vector)
        {
            if (vector == null)
            {
                return "?";
            }

            var x = GameReflect.Describe(GameReflect.Read(vector, "x", "X"));
            var y = GameReflect.Describe(GameReflect.Read(vector, "y", "Y"));
            var z = GameReflect.Describe(GameReflect.Read(vector, "z", "Z"));

            return x + "," + y + "," + z;
        }

        // 安全转 int
        static int ToInt(object value, int fallback)
        {
            if (value == null)
            {
                return fallback;
            }

            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return fallback;
            }
        }

        // 调用无参实例方法
        static object InvokeNoArg(object target, string name)
        {
            try
            {
                var method = target.GetType().GetMethod(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null);

                return method == null ? null : method.Invoke(target, null);
            }
            catch
            {
                return null;
            }
        }

        // 调用单 int 参数的实例方法
        static object InvokeIntArg(object target, string name, int arg)
        {
            try
            {
                var method = target.GetType().GetMethod(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(int) },
                    null);

                return method == null ? null : method.Invoke(target, new object[] { arg });
            }
            catch
            {
                return null;
            }
        }
    }
}
