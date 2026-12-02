using System;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

[BurstCompile, UpdateAfter(typeof(PickableSystem)), UpdateAfter(typeof(LevelSystem))]
public partial struct LevelPickableSystem : ISystem
{
    private const int GoldEggAutoUpgradeStyleIndex = 2;
    private const int GoldEggBranchStyleIndex = 3;
    private const int GoldEggSelectionIndex = 0;

    private struct Result
    {
        public int selection;
        public bool isGoldEgg;
        public bool isSettlementGoldEgg;
        public int index;
        public int count;
        public float timeScale;
        public Entity entity;
        public Entity version;
    }

    private static void __EnqueueSkill(
        in LevelPickableSkill skill, Entity player, Entity source, int count, NativeQueue<Result> results,
        bool isSettlementGoldEgg = false)
    {
        Result result;
        result.version = source;
        result.selection = skill.selection;
        result.isGoldEgg = skill.priorityToStyleIndex == GoldEggAutoUpgradeStyleIndex;
        result.isSettlementGoldEgg = isSettlementGoldEgg;
        result.count = count;
        result.timeScale = skill.timeScale;
        result.entity = player;
        for (int i = 0; i < count; ++i)
        {
            result.index = i;
            results.Enqueue(result);
        }
    }

    [BurstCompile, WithAbsent(typeof(LevelPickableSkill))]
    private partial struct CollectDirect : IJobEntity
    {
        public Entity localPlayer;
        public Random random;
        [ReadOnly] public ComponentLookup<LevelSkillDefinitionData> playerDefinitions;
        [ReadOnly] public ComponentLookup<SpawnerDefinitionData> spawnerDefinitions;
        public NativeQueue<Result> results;
        public EntityCommandBuffer commands;

        private void Execute(Entity entity, in LevelSpawnSkillSelection selection, in SpawnerEntity source)
        {
            if (spawnerDefinitions.HasComponent(source.spawner))
            {
                if (!playerDefinitions.HasComponent(localPlayer))
                    return;

                int count = random.NextInt(selection.skill.min, selection.skill.max + 1);
                __EnqueueSkill(selection.skill, localPlayer, entity, count, results);
            }

            commands.DestroyEntity(entity);
        }
    }

    [BurstCompile]
    private partial struct CollectGoldEggRequests : IJobEntity
    {
        public Entity localPlayer;
        [ReadOnly] public ComponentLookup<LevelSkillDefinitionData> playerDefinitions;
        public NativeQueue<Result> results;

        private void Execute(Entity entity, ref LevelGoldEggRequest request)
        {
            if (request.state != LevelGoldEggRequest.State.Pending)
                return;

            if (request.player != localPlayer || !playerDefinitions.HasComponent(localPlayer))
                return;

            var skill = new LevelPickableSkill
            {
                selection = GoldEggSelectionIndex,
                priorityToStyleIndex = GoldEggAutoUpgradeStyleIndex,
                timeScale = 0.0f
            };
            __EnqueueSkill(skill, localPlayer, entity, math.max(1, request.rollCount), results, isSettlementGoldEgg: true);
            request.state = LevelGoldEggRequest.State.Queued;
        }
    }
    
    private struct Collect
    {
        public Random random;
        
        [ReadOnly] 
        public NativeArray<Entity> entityArray;

        [ReadOnly] 
        public NativeArray<PickableStatus> states;

        [ReadOnly] 
        public NativeArray<LevelPickableSkill> skills;

        [ReadOnly] 
        public NativeArray<LevelPickableItem> items;

        public DynamicBuffer<LevelItem> levelItems;

        public NativeQueue<Result> results;

        public void Execute(int index)
        {
            Entity entity = states[index].entity;
            if (entity == Entity.Null)
                return;

            if (index < skills.Length)
            {
                var skill = skills[index];
                int count = random.NextInt(skill.min, skill.max + 1);
                __EnqueueSkill(skill, entity, entityArray[index], count, results);
            }

            if (index < items.Length && levelItems.IsCreated)
            {
                var item = items[index];
                
                int numLevelItems = levelItems.Length, i;
                for (i = 0; i < numLevelItems; ++i)
                {
                    ref var levelItem = ref levelItems.ElementAt(i);
                    if (levelItem.name == item.name)
                    {
                        levelItem.count += random.NextInt(item.min, item.max + 1);
                        
                        if(levelItem.count < 0)
                            levelItems.RemoveAtSwapBack(i);
                        
                        break;
                    }
                }

                if (i == numLevelItems)
                {
                    LevelItem levelItem;
                    levelItem.count = random.NextInt(item.min, item.max + 1);
                    if (levelItem.count > 0)
                    {
                        levelItem.name = item.name;

                        levelItems.Add(levelItem);
                    }
                }
            }
        }
    }

    [BurstCompile]
    private struct CollectEx : IJobChunk
    {
        public double time;

        public Entity levelEntity;
        
        public BufferLookup<LevelItem> levelItems;

        [ReadOnly] 
        public EntityTypeHandle entityType;
        
        [ReadOnly] 
        public ComponentTypeHandle<PickableStatus> statusType;

        public ComponentTypeHandle<LevelPickableSkill> skillType;

        public ComponentTypeHandle<LevelPickableItem> itemType;

        public NativeQueue<Result> results;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask,
            in v128 chunkEnabledMask)
        {
            ulong hash = math.asulong(time);
            
            Collect collect;
            collect.random = Random.CreateFromIndex((uint)(hash >> 32) ^ (uint)hash ^ (uint)unfilteredChunkIndex);
            collect.entityArray = chunk.GetNativeArray(entityType);
            collect.states = chunk.GetNativeArray(ref statusType);
            collect.skills = chunk.GetNativeArray(ref skillType);
            collect.items = chunk.GetNativeArray(ref itemType);
            collect.levelItems = levelItems.HasBuffer(levelEntity) ? levelItems[levelEntity] :　default;
            collect.results = results;

            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                collect.Execute(i);
                
                if(i < collect.skills.Length)
                    chunk.SetComponentEnabled(ref skillType, i, false);
                
                if(i < collect.items.Length)
                    chunk.SetComponentEnabled(ref itemType, i, false);
            }
        }
    }

#if !DEBUG
    [BurstCompile]
#endif
    private struct Select : IJob
    {
        public double time;
        public Entity localPlayer;

        [ReadOnly]
        public ComponentLookup<LevelSkillDefinitionData> definitions;
        
        [ReadOnly]
        public BufferLookup<SkillActiveIndex> skillActiveIndices;
        
        [ReadOnly]
        public BufferLookup<LevelSkillMask> skillMasks;

        [ReadOnly]
        public BufferLookup<LevelSkillGroup> skillGroups;

        [ReadOnly]
        public BufferLookup<LevelSkillOpcode> skillOpcodes;

        public BufferLookup<LevelSkill> skills;

        public ComponentLookup<LevelSkillVersion> versions;
        public ComponentLookup<LevelGoldEggRequest> goldEggRequests;
        [ReadOnly] public BufferLookup<LevelGoldEggSkillPriority> goldEggPriorities;

        public NativeQueue<Result> results;

        public NativeReference<Random> selectionRandom;

        public void Execute()
        {
            if (!this.skills.TryGetBuffer(localPlayer, out var skills) || 
                !definitions.TryGetComponent(localPlayer, out var definition))
            {
                results.Clear();

                return;
            }

            if (this.skills.IsBufferEnabled(localPlayer))
                return;

            versions.TryGetComponent(localPlayer, out var version);
            
            skills.Clear();

            var skillOpcodes = this.skillOpcodes.TryGetBuffer(localPlayer, out var skillOpcodeList)
                ? skillOpcodeList.AsNativeArray()
                : default;
            var skillGroups = this.skillGroups.TryGetBuffer(localPlayer, out var skillGroupList)
                ? skillGroupList.AsNativeArray()
                : default;
            var skillMasks = this.skillMasks.TryGetBuffer(localPlayer, out var skillMaskList)
                ? skillMaskList.AsNativeArray()
                : default;
            var skillActiveIndices = this.skillActiveIndices[localPlayer];
            while (results.TryDequeue(out Result result))
            {
                LevelGoldEggRequest goldEggRequest = default;
                if (result.isSettlementGoldEgg &&
                    (result.entity != localPlayer || !goldEggRequests.TryGetComponent(result.version, out goldEggRequest) ||
                     goldEggRequest.state == LevelGoldEggRequest.State.Complete))
                    continue;

                var random = selectionRandom.Value;
                if (random.state == 0)
                {
                    ulong hash = math.asulong(time);
                    random.InitState(((uint)hash ^ (uint)(hash >> 32)) | 1u);
                }

                // The managed selection system applies the previous choice before disabling this buffer.
                var priorities = result.isSettlementGoldEgg &&
                                 goldEggPriorities.TryGetBuffer(result.version, out var priorityBuffer)
                    ? priorityBuffer.AsNativeArray()
                    : default;
                bool hasCards = definition.definition.Value.SelectUpgrade(
                    skillActiveIndices.AsNativeArray(),
                    skillGroups,
                    skillOpcodes,
                    skillMasks,
                    result.isGoldEgg,
                    ref skills,
                    ref random,
                    out int styleIndex,
                    priorities);
                selectionRandom.Value = random;

                if (!hasCards && result.isSettlementGoldEgg && result.index == 0)
                {
                    goldEggRequest.state = LevelGoldEggRequest.State.Complete;
                    goldEggRequests[result.version] = goldEggRequest;
                }

                // Publish an empty final round only to close a pickup panel that has already opened.
                if (!hasCards && (result.index == 0 || result.index + 1 != result.count ||
                    result.version != version.entity))
                    continue;

                if (result.isGoldEgg)
                    version.priority = styleIndex == 1 ? GoldEggBranchStyleIndex : GoldEggAutoUpgradeStyleIndex;
                else
                    version.priority = styleIndex;
                version.selection = result.selection;
                version.count = result.count;
                version.index = result.index;
                if(version.index == 0)
                    ++version.value;

                version.timeScale = result.timeScale;
                version.entity = result.version;

                versions[localPlayer] = version;
                
                this.skills.SetBufferEnabled(localPlayer, true);
                
                break;
            }
        }
    }

    private EntityTypeHandle __entityType;

    private ComponentTypeHandle<PickableStatus> __statusType;

    private ComponentTypeHandle<LevelPickableItem> __itemType;
    private ComponentTypeHandle<LevelPickableSkill> __skillType;

    private ComponentLookup<LevelSkillVersion> __versions;
    private ComponentLookup<LevelGoldEggRequest> __goldEggRequests;
    private BufferLookup<LevelGoldEggSkillPriority> __goldEggPriorities;
    private ComponentLookup<LevelSkillDefinitionData> __definitions;
    private ComponentLookup<SpawnerDefinitionData> __spawnerDefinitions;

    private BufferLookup<LevelItem> __items;

    private BufferLookup<LevelSkill> __skills;

    private BufferLookup<LevelSkillMask> __skillMasks;
    private BufferLookup<LevelSkillGroup> __skillGroups;
    private BufferLookup<LevelSkillOpcode> __skillOpcodes;

    private BufferLookup<SkillActiveIndex> __skillActiveIndices;
    
    private EntityQuery __group;
    private EntityQuery __directSelectionGroup;
    private EntityQuery __goldEggRequestGroup;

    private NativeQueue<Result> __results;
    private NativeReference<Random> __selectionRandom;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        __entityType = state.GetEntityTypeHandle();
        __statusType = state.GetComponentTypeHandle<PickableStatus>(true);
        __itemType = state.GetComponentTypeHandle<LevelPickableItem>();
        __skillType = state.GetComponentTypeHandle<LevelPickableSkill>();
        
        __versions = state.GetComponentLookup<LevelSkillVersion>();
        __goldEggRequests = state.GetComponentLookup<LevelGoldEggRequest>();
        __goldEggPriorities = state.GetBufferLookup<LevelGoldEggSkillPriority>(true);
        __definitions = state.GetComponentLookup<LevelSkillDefinitionData>(true);
        __spawnerDefinitions = state.GetComponentLookup<SpawnerDefinitionData>(true);
        __items = state.GetBufferLookup<LevelItem>();
        __skills = state.GetBufferLookup<LevelSkill>();
        __skillMasks = state.GetBufferLookup<LevelSkillMask>(true);
        __skillGroups = state.GetBufferLookup<LevelSkillGroup>(true);
        __skillOpcodes =  state.GetBufferLookup<LevelSkillOpcode>(true);
        __skillActiveIndices = state.GetBufferLookup<SkillActiveIndex>(true);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __group = builder
                .WithAll<SimulationEvent>()
                .WithAny<LevelPickableSkill, LevelPickableItem>()
                .WithNone<Pickable>()
                .Build(ref state);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __directSelectionGroup = builder
                .WithAll<LevelSpawnSkillSelection, SpawnerEntity>()
                .WithAbsent<LevelPickableSkill>()
                .Build(ref state);

        __goldEggRequestGroup = state.GetEntityQuery(ComponentType.ReadWrite<LevelGoldEggRequest>());
        
        state.RequireForUpdate<ThirdPersonPlayer>();

        __results = new NativeQueue<Result>(Allocator.Persistent);
        __selectionRandom = new NativeReference<Random>(Allocator.Persistent);
    }

    [BurstCompile]
    public void OnDestroy(ref SystemState state)
    {
        __results.Dispose();
        __selectionRandom.Dispose();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        __entityType.Update(ref state);
        __statusType.Update(ref state);
        __skillType.Update(ref state);
        __itemType.Update(ref state);
        __items.Update(ref state);

        double time = SystemAPI.Time.ElapsedTime;
        
        CollectEx collect;
        collect.time = time;
        SystemAPI.TryGetSingletonEntity<LevelItem>(out collect.levelEntity);
        collect.levelItems = __items;
        
        collect.entityType = __entityType;
        collect.itemType = __itemType;
        collect.skillType = __skillType;
        collect.statusType = __statusType;
        collect.results = __results;

        var jobHandle = collect.ScheduleByRef(__group, state.Dependency);

        __versions.Update(ref state);
        __goldEggRequests.Update(ref state);
        __goldEggPriorities.Update(ref state);
        __definitions.Update(ref state);
        __skills.Update(ref state);
        __skillMasks.Update(ref state);
        __skillGroups.Update(ref state);
        __skillOpcodes.Update(ref state);
        __skillActiveIndices.Update(ref state);

        Entity localPlayer = SystemAPI.GetSingleton<ThirdPersonPlayer>().ControlledCharacter;
        if (!__directSelectionGroup.IsEmptyIgnoreFilter)
        {
            __spawnerDefinitions.Update(ref state);
            ulong hash = math.asulong(time);

            var direct = new CollectDirect
            {
                localPlayer = localPlayer,
                random = new Random(((uint)hash ^ (uint)(hash >> 32)) | 1u),
                playerDefinitions = __definitions,
                spawnerDefinitions = __spawnerDefinitions,
                results = __results,
                commands = SystemAPI.GetSingleton<BeginInitializationEntityCommandBufferSystem.Singleton>()
                    .CreateCommandBuffer(state.WorldUnmanaged)
            };
            jobHandle = direct.Schedule(__directSelectionGroup, jobHandle);
        }

        if (!__goldEggRequestGroup.IsEmptyIgnoreFilter)
        {
            var collectGoldEgg = new CollectGoldEggRequests
            {
                localPlayer = localPlayer,
                playerDefinitions = __definitions,
                results = __results
            };
            jobHandle = collectGoldEgg.Schedule(__goldEggRequestGroup, jobHandle);
        }
        
        Select select;
        select.time = time;
        select.localPlayer = localPlayer;
        select.definitions = __definitions;
        select.skillActiveIndices = __skillActiveIndices;
        select.skillMasks = __skillMasks;
        select.skillGroups = __skillGroups;
        select.skillOpcodes = __skillOpcodes;
        select.skills = __skills;
        select.versions = __versions;
        select.goldEggRequests = __goldEggRequests;
        select.goldEggPriorities = __goldEggPriorities;
        select.results = __results;
        select.selectionRandom = __selectionRandom;
        state.Dependency = select.ScheduleByRef(jobHandle);
    }
}
