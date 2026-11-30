using System;
using Unity.Burst;
using Unity.CharacterController;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Entities.Serialization;
using Unity.Transforms;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.GraphicsIntegration;
using ZG;
using Math = ZG.Mathematics.Math;
using Random = Unity.Mathematics.Random;

public enum SpawnerSpace
{
    World, 
    Local
}


/*public struct SpawnerAttribute
{
    public int hp;
    public int hpMax;
    public int level;
    public int levelMax;
    public int exp;
    public int expMax;
        
    public float speedScale;
    public float speedScaleMax;
        
    public float speedScaleBuff;
    public float hpBuff;
    public float levelBuff;
    public float expBuff;

    public float interval;
}

public struct SpawnerInstance
{
    public double time;
    public Entity loader;
    public SpawnerEntity entity;
    public LocalTransform localTransform;

    public SpawnerAttribute attribute;

    public bool Instantiate(
        in ComponentLookup<PrefabLoadResult> prefabLoadResults, 
        ref EntityCommandBuffer.ParallelWriter entityManager)
    {
        if (!prefabLoadResults.TryGetComponent(loader, out var prefabLoadResult))
            return false;

        var entity = entityManager.Instantiate(0, prefabLoadResult.PrefabRoot);
        
        entityManager.AddComponent(1, prefabLoadResult.PrefabRoot, this.entity);

        localTransform.Scale = 1.0f;
        entityManager.SetComponent(2, entity, localTransform);

        if (attributeIndex != -1)
        {
            ref var attribute = ref attributes[attributeIndex];

            float times = attribute.interval > math.FLT_MIN_NORMAL ? math.floor(time / attribute.interval) : time;
            
            if (attribute.speedScale > math.FLT_MIN_NORMAL)
            {
                FollowTargetSpeed followTargetSpeed;
                followTargetSpeed.scale = math.min(attribute.speedScale + attribute.speedScaleBuff * times, attribute.speedScaleMax);
                entityManager.SetComponent(2, entity, followTargetSpeed);
            }

            if (attribute.hp != 0)
            {
                EffectTarget effectTarget;
                effectTarget.times = 0;
                effectTarget.hp = math.min((int)math.round(attribute.hp + attribute.hpBuff * times), attribute.hpMax);
                entityManager.SetComponent(2, entity, effectTarget);
            }

            if (attribute.level != 0 || attribute.exp != 0)
            {
                EffectTargetLevel effectTargetLevel;
                effectTargetLevel.value = math.min((int)math.round(attribute.level + attribute.levelBuff * times), attribute.levelMax);
                effectTargetLevel.exp = math.min((int)math.round(attribute.exp + attribute.expBuff * times), attribute.expMax);
                entityManager.SetComponent(2, entity, effectTargetLevel);
            }
        }
    }
}*/

public struct SpawnerAttribute
{
    [Flags]
    public enum Flag
    {
        ReplaceHPAndDamageScale = 0x01
    }
    
    [Serializable]
    public struct Scale
    {
        public float speedScale;
        public float damageScale;
        public float hp;
        public float level;
        public float exp;
        public float gold;

        public bool isVail => math.abs(speedScale) > math.FLT_MIN_NORMAL || 
                       math.abs(damageScale) > math.FLT_MIN_NORMAL || 
                       math.abs(hp) > math.FLT_MIN_NORMAL || 
                       math.abs(level) > math.FLT_MIN_NORMAL || 
                       math.abs(exp) > math.FLT_MIN_NORMAL || 
                       math.abs(gold) > math.FLT_MIN_NORMAL;
    }

    public Flag flag;

    public float hp;
    public float hpMax;
    public float level;
    public float levelMax;
    public float exp;
    public float expMax;
    public float gold;
    public float goldMax;

    public float damageScale;
    public float damageScaleMax;

    public float speedScale;
    public float speedScaleMax;

    public float speedScaleBuff;
    public float damageScaleBuff;
    public float hpBuff;
    public float levelBuff;
    public float expBuff;
    public float goldBuff;

    public float interval;

    public static SpawnerAttribute operator *(in SpawnerAttribute x, in Scale y)
    {
        if (!y.isVail)
            return x;
        
        SpawnerAttribute result;
        result.flag = x.flag;
        
        if (math.abs(y.level) > math.FLT_MIN_NORMAL)
        {
            result.level = x.level * y.level;
            result.levelMax = x.levelMax * y.level;
            result.levelBuff = x.levelBuff * y.level;
        }
        else
        {
            result.level = x.level;
            result.levelMax = 0.0f;
            result.levelBuff = 0.0f;
        }

        if (math.abs(y.exp) > math.FLT_MIN_NORMAL)
        {
            result.exp = x.exp * y.exp;
            result.expMax = x.expMax * y.exp;
            result.expBuff = x.expBuff * y.exp;
        }
        else
        {
            result.exp = x.exp;
            result.expMax = 0.0f;
            result.expBuff = 0.0f;
        }
        
        if (math.abs(y.gold) > math.FLT_MIN_NORMAL)
        {
            result.gold = x.gold * y.gold;
            result.goldMax = x.goldMax * y.gold;
            result.goldBuff = x.goldBuff * y.gold;
        }
        else
        {
            result.gold = x.gold;
            result.goldMax = 0.0f;//x.goldMax;
            result.goldBuff = 0.0f;//x.goldBuff;
        }
        
        float hp, damageScale;
        if ((x.flag & Flag.ReplaceHPAndDamageScale) == Flag.ReplaceHPAndDamageScale)
        {
            hp = y.damageScale;
            damageScale = y.hp;
        }
        else
        {
            hp = y.hp;
            damageScale = y.damageScale;
        }
        
        if (math.abs(hp) > math.FLT_MIN_NORMAL)
        {
            result.hp = x.hp * hp;
            result.hpMax = x.hpMax * hp;
            result.hpBuff = x.hpBuff * hp;
        }
        else
        {
            result.hp = x.hp;
            result.hpMax = 0.0f;
            result.hpBuff = 0.0f;
        }

        if (math.abs(damageScale) > math.FLT_MIN_NORMAL)
        {
            result.damageScale = x.damageScale * damageScale;
            result.damageScaleMax = x.damageScaleMax * damageScale;
            result.damageScaleBuff = x.damageScaleBuff * damageScale;
        }
        else
        {
            result.damageScale = x.damageScale;
            result.damageScaleMax = 0.0f;
            result.damageScaleBuff = 0.0f;
        }
        
        if (math.abs(y.speedScale) > math.FLT_MIN_NORMAL)
        {
            result.speedScale = x.speedScale * y.speedScale;
            result.speedScaleMax = x.speedScaleMax * y.speedScale;
            result.speedScaleBuff = x.speedScaleBuff * y.speedScale;
        }
        else
        {
            result.speedScale = x.speedScale;
            result.speedScaleMax = 0.0f;
            result.speedScaleBuff = 0.0f;
        }

        result.interval = x.interval;
        
        return result;
    }
}

public struct SpawnerDefinition
{
    private struct Collector : ICollector<DistanceHit>
    {
        public bool EarlyOutOnFirstHit => true;

        public float MaxFraction
        {
            get;

            private set;
        }

        public int NumHits
        {
            get;

            private set;
        }

        public bool AddHit(DistanceHit hit)
        {
            if (hit.Material.CollisionResponse == CollisionResponsePolicy.RaiseTriggerEvents)
                return false;

            MaxFraction = hit.Fraction;
            ++NumHits;

            return true;
        }
    }
    
    public struct Area
    {
        public SpawnerSpace space;

        public quaternion from;
        public quaternion to;
        public AABB aabb;
    }
    
    public struct AreaIndex
    {
        public int value;
        public int attributeIndex;
        public LayerMaskAndTags layerMaskAndTags;
    }

    public struct LoaderIndex
    {
        public int value;
        public float chance;
    }

    public struct Spawner
    {
        public int maxCount;
        public int maxCountToNextTime;
        public int minCountToNextTime;
        public int countPerTime;
        public int times;
        public int tryTimesPerArea;
        
        public float startTime;
        public float endTime;
        public float interval;
        public float cooldown;
        
        public LayerMaskAndTags layerMaskAndTags;

        public BlobArray<LoaderIndex> loaderIndices;
        public BlobArray<AreaIndex> areaIndices;
    }

    public struct SpawnerNode
    {
        public const int MAX_DEPTH = 5;
        public const int DEPTH = MAX_DEPTH;

        public int tagMask;
        
        public BlobArray<int> spawnerIndices;
        
        public static int GetCount(int depth = DEPTH)
        {
            //++depth;

            return (1 << depth) - 1;
        }

        public static int GetStartIndexFromLevel(int level)
        {
            return (1 << level) - 1;
        }
        
        public static int GetIndex(int level, int layer)
        {
            return GetStartIndexFromLevel(level) + layer;
        }
        
        public static void FindInfo(
            int minLayer, 
            int maxLayer,
            int depth, 
            out int level, 
            out int layer)
        {
            int pattern = minLayer ^ maxLayer,
                highBit = Math.GetHighestBit(pattern);

            level = math.min(MAX_DEPTH - highBit, depth - 1);
            
            int shift = MAX_DEPTH - level;

            layer = maxLayer >> shift;
        }

        public static void Convert(
            in LayerMaskAndTags layerMaskAndTags, 
            ref FixedList4096Bytes<FixedString32Bytes> tags, 
            out int minLayer, 
            out int maxLayer, 
            out int tagMask)
        {
            if (layerMaskAndTags.layerMask == 0)
            {
                minLayer = 0;
                maxLayer = 31;
            }
            else
            {
                minLayer = Math.GetLowestBit(layerMaskAndTags.layerMask) - 1;
                maxLayer = Math.GetHighestBit(layerMaskAndTags.layerMask) - 1;
            }

            tagMask = 0;
            int tagIndex;
            foreach (var tag in layerMaskAndTags.tags)
            {
                tagIndex = tags.IndexOf(tag);
                if(tagIndex == -1)
                    continue;

                tagMask |= 1 << tagIndex;
            }

            if (tagMask == 0)
                tagMask = -1;
        }

        public static void Build(
            out FixedList4096Bytes<FixedString32Bytes> tags, 
            ref BlobArray<SpawnerNode> nodes, 
            ref BlobBuilderArray<Spawner> spawners, 
            BlobBuilder builder)
        {
            tags = default;
            int i, numSpawners = spawners.Length;
            using (var tagIndices = new UnsafeHashMap<FixedString32Bytes, int>(numSpawners, Allocator.Temp))
            {
                for (i = 0; i < numSpawners; ++i)
                {
                    foreach (var tag in spawners[i].layerMaskAndTags.tags)
                        tagIndices.TryAdd(tag, tagIndices.Count);
                }

				tags.Length = tagIndices.Count;
				//builder.Allocate(ref tags, tagIndices.Count);
                foreach (var pair in tagIndices)
                    tags[pair.Value] = pair.Key;
            }

            using (var nodeSpawnerIndices = new UnsafeParallelMultiHashMap<int, int>(numSpawners, Allocator.Temp))
            {
				var nodeResult = builder.Allocate(ref nodes, GetCount());
				
                int minLayer, maxLayer, tagMask, level, layer, nodeIndex;
                for (i = 0; i < numSpawners; ++i)
                {
                    ref var spawner = ref spawners[i];
                    Convert(spawner.layerMaskAndTags, ref tags, out minLayer, out maxLayer, out tagMask);

                    FindInfo(
                        minLayer,
                        maxLayer,
                        DEPTH,
                        out level,
                        out layer);

                    nodeIndex = GetIndex(level, layer);
                    
                    nodeSpawnerIndices.Add(nodeIndex, i);

                    ref var node = ref nodeResult[nodeIndex];

                    node.tagMask |= tagMask;

                    while (level > 0)
                    {
                        nodeIndex = GetIndex(--level, layer >>= 1);

                        nodeResult[nodeIndex].tagMask |= tagMask;
                    }
                }

                int count;
                BlobBuilderArray<int> spawnerIndices;
                foreach (var pair in nodeSpawnerIndices)
                {
                    nodeIndex = pair.Key;
                    
                    count = nodeSpawnerIndices.CountValuesForKey(nodeIndex);
                    
                    spawnerIndices = builder.Allocate(ref nodeResult[nodeIndex].spawnerIndices, count);

                    i = 0;
                    foreach (var spawnerIndex in nodeSpawnerIndices.GetValuesForKey(nodeIndex))
                        spawnerIndices[i++] = spawnerIndex;
                }
            }
        }
    }

    public FixedList4096Bytes<FixedString32Bytes> tags;

    public BlobArray<Area> areas;
    
    public BlobArray<SpawnerAttribute> attributes;

    public BlobArray<Spawner> spawners;

    public BlobArray<SpawnerNode> nodes;

    public void Update(
        double time, 
        in float3 playerPosition,
        in Entity entity,
        in LayerMaskAndTags layerMaskAndTags, 
        in SpawnerTime spawnerTime, 
        in CollisionWorld collisionWorld, 
        in ComponentLookup<PhysicsCollider> colliders, 
        in ComponentLookup<LevelSpawnSkillSelection> skillSelections,
        in ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers, 
        in ComponentLookup<CharacterInterpolation> characterInterpolations, 
        in ComponentLookup<EffectTargetLevel> targetLevels, 
        in BufferLookup<MessageParameter> messageParameters, 
        in NativeParallelMultiHashMap<SpawnerEntity, Entity> entities,
        in DynamicBuffer<SpawnerPrefab> prefabs, 
        ref DynamicBuffer<SpawnerStatus> states, 
        ref DynamicBuffer<SpawnerEntityCount> entityCounts,
        ref EntityCommandBuffer.ParallelWriter entityManager,
        ref PrefabLoader.ParallelWriter prefabLoader,
        ref Random random, 
        ref int instanceCount)
    {
        int numSpawners = this.spawners.Length;
        states.Resize(numSpawners, NativeArrayOptions.ClearMemory);
        entityCounts.Resize(numSpawners, NativeArrayOptions.ClearMemory);
        
        SpawnerNode.Convert(layerMaskAndTags, ref tags, out int minLayer, out int maxLayer, out int tagMask);
        
        bool isNextLevel;
        int level = 0, shift, currentMinLayer, currentMaxLayer, nodeIndex, numSpawnerIndices, i, j;
        do
        {
            isNextLevel = false;

            shift = SpawnerNode.MAX_DEPTH - level;
            currentMinLayer = minLayer >> shift;
            currentMaxLayer = maxLayer >> shift;
            for (i = currentMinLayer; i <= currentMaxLayer; ++i)
            {
                nodeIndex = SpawnerNode.GetIndex(level, i);

                ref var node = ref nodes[nodeIndex];

                if ((node.tagMask & tagMask) == 0)
                    continue;
                    
                isNextLevel = true;

                numSpawnerIndices = node.spawnerIndices.Length;
                for (j = 0; j < numSpawnerIndices; ++j)
                {
                    ref int spawnerIndex = ref node.spawnerIndices[j];
                    ref var spawner = ref this.spawners[spawnerIndex];

                    Update(
                        spawnerIndex, 
                        time,
                        playerPosition,
                        entity,
                        layerMaskAndTags, 
                        spawnerTime, 
                        collisionWorld,
                        colliders, 
                        skillSelections,
                        physicsGraphicalInterpolationBuffers, 
                        characterInterpolations, 
                        targetLevels, 
                        messageParameters, 
                        entities, 
                        prefabs,
                        ref spawner, 
                        ref states.ElementAt(spawnerIndex), 
                        ref entityCounts.ElementAt(spawnerIndex), 
                        ref entityManager, 
                        ref prefabLoader, 
                        ref random, 
                        ref instanceCount);
                }
            }

            ++level;
        }
        while (isNextLevel && level < SpawnerNode.DEPTH);

        /*for (int i = 0; i < numSpawners; ++i)
        {
            ref var spawner = ref this.spawners[i];

            Update(
                i, 
                time,
                playerPosition,
                entity,
                layerMaskAndTags, 
                spawnerTime, 
                collisionWorld,
                colliders, 
                physicsGraphicalInterpolationBuffers, 
                characterInterpolations, 
                targetLevels, 
                messageParameters, 
                entities, 
                prefabs,
                ref spawner, 
                ref states.ElementAt(i), 
                ref entityCounts.ElementAt(i), 
                ref entityManager, 
                ref prefabLoader, 
                ref random, 
                ref instanceCount);
        }*/
    }
    
    public bool Update(
        int index, 
        double time, 
        in float3 playerPosition, 
        in Entity entity, 
        in LayerMaskAndTags layerMaskAndTags, 
        in SpawnerTime spawnerTime, 
        in CollisionWorld collisionWorld, 
        in ComponentLookup<PhysicsCollider> colliders, 
        in ComponentLookup<LevelSpawnSkillSelection> skillSelections,
        in ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers, 
        in ComponentLookup<CharacterInterpolation> characterInterpolations, 
        in ComponentLookup<EffectTargetLevel> targetLevels, 
        in BufferLookup<MessageParameter> messageParameters, 
        in NativeParallelMultiHashMap<SpawnerEntity, Entity> entities, 
        in DynamicBuffer<SpawnerPrefab> prefabs, 
        ref Spawner data, 
        ref SpawnerStatus status, 
        ref SpawnerEntityCount count,
        ref EntityCommandBuffer.ParallelWriter entityManager, 
        ref PrefabLoader.ParallelWriter prefabLoader,
        ref Random random, 
        ref int instanceCount)
    {
        if (!layerMaskAndTags.IsSupersetOf(data.layerMaskAndTags))
        {
            //status = default;
            
            return false;
        }

        float currentTime = (float)(time - spawnerTime.value);//(float)(time - status.startTime);
        /*if (status.startTime < math.DBL_MIN_NORMAL)
            status.startTime = time;*/

        if (/*status.startTime + */data.startTime > currentTime || 
            data.endTime > math.FLT_MIN_NORMAL && /*status.startTime + */data.endTime < currentTime)
            return false;
        
        float chance = random.NextFloat();
        int numLoaderIndices = data.loaderIndices.Length, i;
        for (i = 0; i < numLoaderIndices; ++i)
        {
            ref var loaderIndex = ref data.loaderIndices[i];
            if (loaderIndex.chance < chance)
            {
                chance -= loaderIndex.chance;

                continue;
            }

            break;
        }

        Entity prefab;
        if (i < numLoaderIndices)
        {
            if (!prefabLoader.TryGetOrLoadPrefabRoot(prefabs[data.loaderIndices[i].value].prefab, out prefab))
                return false;
        }
        else
            prefab = Entity.Null;
        
        /*if (spawnerTime.version != status.version)
        {
            status = default;

            status.version = spawnerTime.version;
        }*/

        SpawnerEntity spawnerEntity;
        spawnerEntity.spawner = entity;
        spawnerEntity.spawnerIndex = index;
        spawnerEntity.loaderIndex = i;
        
        int entityCount = entities.CountValuesForKey(spawnerEntity) + count.value;
        bool result = false;
        while(status.cooldown < time || status.count == 0 && entityCount < data.maxCountToNextTime)
        {
            if (status.count < data.countPerTime)
            {
                if (data.maxCount > 0 && System.Threading.Interlocked.Increment(ref instanceCount) - 1 > data.maxCount)
                {
                    System.Threading.Interlocked.Decrement(ref instanceCount);
                    
                    break;
                }

                if (prefab == Entity.Null || 
                    __Apply(
                        currentTime, 
                        playerPosition,
                        prefab,
                        layerMaskAndTags, 
                        spawnerEntity,
                        collisionWorld,
                        colliders,
                        skillSelections,
                        physicsGraphicalInterpolationBuffers,
                        characterInterpolations, 
                        targetLevels, 
                        messageParameters, 
                        ref random,
                        ref entityManager,
                        ref data))
                {
                    //System.Threading.Interlocked.Increment(ref instanceCount);

                    ++entityCount;
                    
                    ++count.value;
                    
                    ++status.count;

                    if(data.interval > math.FLT_MIN_NORMAL)
                        status.cooldown = time + data.interval;
                    
                    result = true;
                }
                else 
                {
                    System.Threading.Interlocked.Decrement(ref instanceCount);

                    if (data.interval > math.FLT_MIN_NORMAL)
                    {
                        status.cooldown = time + data.interval;

                        break;
                    }
                    
                    ++status.count;
                }
            }
            else if ((data.times < 1 || status.times + 1 < data.times) && data.minCountToNextTime >= entityCount)
            {
                ++status.times;

                status.count = 0;

                status.cooldown = time + data.cooldown;
            }
            else
                break;
            
        }

        return result;
    }

    private bool __Apply(
        float time, 
        in float3 playerPosition,
        in Entity prefab,
        in LayerMaskAndTags layerMaskAndTags, 
        in SpawnerEntity spawnerEntity,
        in CollisionWorld collisionWorld,
        in ComponentLookup<PhysicsCollider> colliders,
        in ComponentLookup<LevelSpawnSkillSelection> skillSelections,
        in ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers, 
        in ComponentLookup<CharacterInterpolation> characterInterpolations, 
        in ComponentLookup<EffectTargetLevel> targetLevels, 
        in BufferLookup<MessageParameter> messageParameters, 
        ref Random random,
        ref EntityCommandBuffer.ParallelWriter entityManager, 
        ref Spawner data)
    {
        int areaIndex = -1, attributeIndex = -1, numAreaIndices = data.areaIndices.Length, randomOffset = random.NextInt(0, numAreaIndices), i;
        for (i = 0; i < numAreaIndices; ++i)
        {
            ref var temp = ref data.areaIndices[(i + randomOffset) % numAreaIndices];
            if(!layerMaskAndTags.IsSupersetOf(temp.layerMaskAndTags))
                continue;
            
            /*if(temp.startTime > time)
                continue;

            if(temp.endTime > math.FLT_MIN_NORMAL && temp.endTime < time)
                continue;*/

            areaIndex = temp.value;

            attributeIndex = temp.attributeIndex;

            break;
        }

        if (areaIndex == -1)
            return false;

        if (skillSelections.TryGetComponent(prefab, out var selection))
        {
            // Keep the spawner's presence and completion tracking without creating a pickup.
            var request = entityManager.CreateEntity(0);
            entityManager.AddComponent(1, request, spawnerEntity);
            entityManager.AddComponent(1, request, selection);
            return true;
        }

        ref var area = ref areas[areaIndex];
        
        LocalTransform localTransform;
        localTransform.Rotation = math.slerp(area.from, area.to, random.NextFloat(0.0f, 1.0f));
        localTransform.Position = random.NextFloat3(area.aabb.Min, area.aabb.Max);
        if (area.space == SpawnerSpace.Local)
        {
            localTransform.Position.x += playerPosition.x;
            localTransform.Position.z += playerPosition.z;
        }

        if (data.tryTimesPerArea >= 0 && colliders.TryGetComponent(prefab, out var physicsCollider) && physicsCollider.IsValid)
        {
            Collector collector = default;
            int tryTimes = math.max(1, data.tryTimesPerArea);
            for (i = 0; i < tryTimes; ++i)
            {
                if (!collisionWorld.CalculateDistance(new ColliderDistanceInput(
                        physicsCollider.Value,
                        collisionWorld.CollisionTolerance,
                        math.RigidTransform(localTransform.Rotation, localTransform.Position)), 
                        ref collector))
                    break;
                
                localTransform.Rotation = math.slerp(area.from, area.to, random.NextFloat(0.0f, 1.0f));
                localTransform.Position = random.NextFloat3(area.aabb.Min, area.aabb.Max);
                if (area.space == SpawnerSpace.Local)
                    localTransform.Position += playerPosition;
            }
            
            if (i == tryTimes)
                return false;
        }

        var entity = entityManager.Instantiate(0, prefab);

        entityManager.AddComponent(1, entity, spawnerEntity);

        localTransform.Scale = 1.0f;
        entityManager.SetComponent(2, entity, localTransform);

        if (physicsGraphicalInterpolationBuffers.HasComponent(prefab))
        {
            PhysicsGraphicalInterpolationBuffer physicsGraphicalInterpolationBuffer;
            physicsGraphicalInterpolationBuffer.PreviousVelocity = default;
            physicsGraphicalInterpolationBuffer.PreviousTransform =
                math.RigidTransform(localTransform.Rotation, localTransform.Position);
            entityManager.SetComponent(2, entity, physicsGraphicalInterpolationBuffer);
        }
        
        if (characterInterpolations.TryGetComponent(prefab, out var characterInterpolation))
        {
            characterInterpolation.InterpolationFromTransform =
                math.RigidTransform(localTransform.Rotation, localTransform.Position);
            entityManager.SetComponent(2, entity, characterInterpolation);
        }
        
        if (attributeIndex != -1)
        {
            var attribute = attributes[attributeIndex];
            attribute *= SpawnerShared.attributeScale;

            float times = attribute.interval > math.FLT_MIN_NORMAL ? math.floor(time / attribute.interval) : time;
            
            if (attribute.speedScale > math.FLT_MIN_NORMAL && attribute.speedScaleMax > math.FLT_MIN_NORMAL)
            {
                FollowTargetSpeed followTargetSpeed;
                followTargetSpeed.scale = math.min(attribute.speedScale + attribute.speedScaleBuff * times, attribute.speedScaleMax);
                entityManager.SetComponent(2, entity, followTargetSpeed);
            }

            if (attribute.damageScale > math.FLT_MIN_NORMAL && attribute.damageScaleMax > math.FLT_MIN_NORMAL)
            {
                EffectDamage effectDamage;
                effectDamage.scale = math.min(attribute.damageScale + attribute.damageScaleBuff * times, attribute.damageScaleMax);
                effectDamage.layerMaskAndTags = LayerMaskAndTags.AllLayers;
                entityManager.AddComponent(1, entity, effectDamage);
            }

            if (math.abs(attribute.hp) > math.FLT_MIN_NORMAL || attribute.hpMax > math.FLT_MIN_NORMAL)
            {
                EffectTarget effectTarget;
                effectTarget.times = 0;
                effectTarget.hp = __Round(math.min(attribute.hp + attribute.hpBuff * times, attribute.hpMax), ref random);
                effectTarget.shield = 0;
                effectTarget.immunizedTime = 0.0f;
                effectTarget.invincibleTime = 0.0f;
                effectTarget.time = time;
                entityManager.SetComponent(2, entity, effectTarget);

                if (messageParameters.TryGetBuffer(prefab, out var source))
                {
                    var destination = entityManager.SetBuffer<MessageParameter>(2, entity);
                    destination.CopyFrom(source);
                    int count = destination.Length;
                    
                    for (i = 0; i < count; ++i)
                    {
                        ref var messageParameter = ref destination.ElementAt(i);
                        switch ((EffectAttributeID)messageParameter.id)
                        {
                            case EffectAttributeID.HPMax:
                            case EffectAttributeID.HP:
                                messageParameter.value = effectTarget.hp;
                                break;
                            case EffectAttributeID.Shield:
                                messageParameter.value = effectTarget.shield;
                                break;
                        }
                    }
                }
            }

            if (targetLevels.TryGetComponent(prefab, out var effectTargetLevel))
            {
                bool isChanged = false;
                if (math.abs(attribute.level) > math.FLT_MIN_NORMAL || attribute.levelMax > math.FLT_MIN_NORMAL)
                {
                    effectTargetLevel.value =
                        __Round(math.min(attribute.level + attribute.levelBuff * times, attribute.levelMax),
                            ref random);

                    isChanged = true;
                }

                if (math.abs(attribute.exp) > math.FLT_MIN_NORMAL || attribute.expMax > math.FLT_MIN_NORMAL)
                {
                    effectTargetLevel.exp =
                        __Round(math.min(attribute.exp + attribute.expBuff * times, attribute.expMax), ref random);
                    
                    isChanged = true;
                }

                if (math.abs(attribute.gold) > math.FLT_MIN_NORMAL || attribute.goldMax > math.FLT_MIN_NORMAL)
                {
                    effectTargetLevel.gold =
                        __Round(math.min(attribute.gold + attribute.goldBuff * times, attribute.goldMax), ref random);
                    
                    isChanged = true;
                }

                if(isChanged)
                    entityManager.SetComponent(2, entity, effectTargetLevel);
            }
        }

        return true;
    }

    private static int __Round(float value, ref Random random)
    {
        return (int)math.select(math.floor(value), math.ceil(value),
            math.frac(value) > random.NextFloat());
    }
}

public struct SpawnerDefinitionData : IComponentData
{
    public BlobAssetReference<SpawnerDefinition> definition;
}

public struct SpawnerLayerMaskAndTagsOverride : IComponentData
{
    public LayerMaskAndTags value;
}

public struct SpawnerLayerMaskAndTagsInclude : IComponentData
{
    public LayerMaskAndTags value;
}

public struct SpawnerLayerMaskAndTagsExclude : IComponentData
{
    public LayerMaskAndTags value;
}

public struct SpawnerLayerMaskAndTags : IComponentData
{
    public LayerMaskAndTags value;

    public readonly LayerMaskAndTags Get(
        in SpawnerLayerMaskAndTagsOverride overrideValue,
        in SpawnerLayerMaskAndTagsInclude includeValue,
        in SpawnerLayerMaskAndTagsExclude excludeValue)
    {
        var result = overrideValue.value.isEmpty ? value : overrideValue.value;
        result |= SpawnerShared.layerMaskAndTags;
        result = LayerMaskAndTags.Except((result | includeValue.value), excludeValue.value);
        
        return result;
    }
}

public struct SpawnerTime : IComponentData
{
    //public int version;
    public double value;
}

public struct SpawnerPrefab : IBufferElementData
{
    public EntityPrefabReference prefab;
}

public struct SpawnerEntityCount : IBufferElementData
{
    public int value;
}

public struct SpawnerStatus : IBufferElementData
{
    public int version;
    public int count;
    public int times;
    public double cooldown;
    //public double startTime;
}

public struct SpawnerEntity : IComponentData, IEquatable<SpawnerEntity>, IComparable<SpawnerEntity>
{
    public Entity spawner;
    public int spawnerIndex;
    public int loaderIndex;

    public int CompareTo(SpawnerEntity other)
    {
        int result = spawner.CompareTo(other.spawner);
        if (result == 0)
        {
            result = spawnerIndex.CompareTo(other.spawnerIndex);
            if(result == 0)
                result = loaderIndex.CompareTo(other.loaderIndex);
        }

        return result;
    }
    
    public bool Equals(SpawnerEntity other)
    {
        return spawner == other.spawner && spawnerIndex == other.spawnerIndex && loaderIndex == other.loaderIndex;
    }

    public override int GetHashCode()
    {
        return spawner.GetHashCode() ^ spawnerIndex ^ loaderIndex;
    }
}


public struct SpawnerTrigger : IBufferElementData
{
    public uint belongs;
    public LayerMaskAndTags layerMaskAndTags;
}

public static class SpawnerShared
{
    private struct LayerMaskAndTags
    {
        private static readonly SharedStatic<global::LayerMaskAndTags> Value =
            SharedStatic<global::LayerMaskAndTags>.GetOrCreate<LayerMaskAndTags>();

        public static ref global::LayerMaskAndTags value => ref Value.Data;
    }

    private struct AttributeScale
    {
        private static readonly SharedStatic<SpawnerAttribute.Scale> Value =
            SharedStatic<SpawnerAttribute.Scale>.GetOrCreate<AttributeScale>();

        public static ref SpawnerAttribute.Scale value => ref Value.Data;
    }

    private struct LevelAttributeScale
    {
        private static readonly SharedStatic<SpawnerAttribute.Scale> Value =
            SharedStatic<SpawnerAttribute.Scale>.GetOrCreate<LevelAttributeScale>();

        public static ref SpawnerAttribute.Scale value => ref Value.Data;
    }

    public static ref global::LayerMaskAndTags layerMaskAndTags => ref LayerMaskAndTags.value;
    
    public static ref SpawnerAttribute.Scale attributeScale => ref AttributeScale.value;
}
