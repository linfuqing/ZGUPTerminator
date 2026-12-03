using System;
using System.Threading;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.CharacterController;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Entities.Serialization;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.GraphicsIntegration;
using Unity.Transforms;
using ZG;
using Math = ZG.Mathematics.Math;
using Random = Unity.Mathematics.Random;

#if UNITY_6000_5_OR_NEWER
using EntityID = UnityEngine.EntityId;
#else
using EntityID = System.Int32;
#endif

[assembly:RegisterGenericJobType(typeof(BufferLookupBufferJob<Message>))]

[BurstCompile, 
 CreateAfter(typeof(PrefabLoaderSystem)), 
 UpdateInGroup(typeof(TransformSystemGroup), OrderLast = true), 
 UpdateBefore(typeof(CopyMatrixToTransformSystem)), 
 UpdateAfter(typeof(AnimationCurveUpdateSystem))]
public partial struct EffectSystem : ISystem
{
    [Flags]
    private enum EnabledFlags
    {
        Message = 0x01,
        StatusTarget = 0x02, 
        Destroyed = 0x04, 
        Die = 0x08,
        Drop = 0x10 | Die,
        Recovery = 0x20, 
        Invincible = 0x40,
        KeepDamage = 0x80
    }

    private struct BuffKey : IEquatable<BuffKey>
    {
        public FixedString32Bytes name;
        public Entity parent;
        
        public bool isEmpty => name.IsEmpty || parent == Entity.Null;

        public bool Equals(BuffKey other)
        {
            return name == other.name && parent == other.parent;
        }

        public override int GetHashCode()
        {
            return name.GetHashCode() ^ parent.GetHashCode();
        }
    }
    
    private struct BuffValue
    {
        public Entity entity;
        public float damageScale;
        public int times;
    }

    private struct DamageInstance
    {
        public int index;
        public int buffCapacity;
        public float buffInterval;
        public float buffScalePerCount;
        //public float buffScale;
        public float scale;
        public FixedString32Bytes buffName;
        public RigidTransform transform;
        public Entity parent;
        public Entity root;
        public LayerMaskAndTags layerMaskAndTags;
        public EntityPrefabReference entityPrefabReference;
        public FixedList512Bytes<EffectMessage> messages;

        /*public float GetScale()
        {
            return buffScale > math.FLT_MIN_NORMAL ? buffScale * scale : scale;
        }*/
        
        /*public float GetScale(float buffTimes)
        {
            float buffScale = this.buffScale + buffScalePerCount * buffTimes;
            return buffScale > math.FLT_MIN_NORMAL ? buffScale * scale : scale;
        }*/

        public Entity Instantiate(
            double time,
            in ComponentLookup<CopyMatrixToTransformInstanceID> copyMatrixToTransformInstanceIDs, 
            ref BufferLookup<Message> messages, 
            ref BufferLookup<MessageParameter> messageParameters, 
            ref ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers,
            ref ComponentLookup<CharacterInterpolation> characterInterpolations, 
            ref EntityCommandBuffer entityManager,
            ref PrefabLoader.Writer prefabLoader, 
            ref Random random)
        {
            if (!prefabLoader.TryGetOrLoadPrefabRoot(entityPrefabReference, out Entity prefabRoot))
                return Entity.Null;
            
            Entity entity = entityManager.Instantiate(prefabRoot);

            entityManager.SetComponent(entity,
                LocalTransform.FromPositionRotation(transform.pos,
                    transform.rot));

            if (physicsGraphicalInterpolationBuffers.HasComponent(prefabRoot))
            {
                PhysicsGraphicalInterpolationBuffer physicsGraphicalInterpolationBuffer;
                physicsGraphicalInterpolationBuffer.PreviousVelocity = default;
                physicsGraphicalInterpolationBuffer.PreviousTransform = transform;
                entityManager.SetComponent(entity, physicsGraphicalInterpolationBuffer);
            }
        
            if (characterInterpolations.TryGetComponent(prefabRoot, out var characterInterpolation))
            {
                characterInterpolation.InterpolationFromTransform = transform;
                entityManager.SetComponent(entity, characterInterpolation);
            }

            if (parent != Entity.Null)
            {
                Parent parent;
                parent.Value = this.parent;
                entityManager.AddComponent(entity, parent);
            }

            if (root != Entity.Null)
            {
                EffectDamageParent damageParent;
                damageParent.index = index;
                damageParent.entity = root;
                entityManager.AddComponent(entity, damageParent);
            }

            EffectDamage damage;
            damage.layerMaskAndTags = layerMaskAndTags;
            damage.scale = scale;
            entityManager.AddComponent(entity, damage);

            if (!buffName.IsEmpty)
            {
                EffectTargetBuff buff;
                buff.times = 0;
                buff.time = time;
                buff.name = buffName;
                entityManager.AddComponent(entity, buff);
            }

            int numMessages = this.messages.Length;
            if (numMessages > 0 && 
                messages.HasBuffer(prefabRoot))
            {
                EntityID entityID;
                if (copyMatrixToTransformInstanceIDs.TryGetComponent(root,
                        out var copyMatrixToTransformInstanceID))
                {
                    entityID = copyMatrixToTransformInstanceID.value;
                }
                else
                {
                    entityID = default;
                }
                
                MessageParameter targetMessageParameter;
                Message targetMessage;
                EffectMessage message;
                var targetMessages = entityManager.SetBuffer<Message>(entity);
                var targetMessageParameters = messageParameters.HasBuffer(prefabRoot)
                    ? entityManager.SetBuffer<MessageParameter>(entity)
                    : default;
                for (int i = 0; i < numMessages; ++i)
                {
                    message = this.messages[i];

                    targetMessage.key = random.NextInt();
                    targetMessage.name = message.name;
                    targetMessage.value = message.value;
                    targetMessages.Add(targetMessage);

                    if (targetMessageParameters.IsCreated)
                    {
                        targetMessageParameter.messageKey = targetMessage.key;
                        targetMessageParameter.id = (int)EffectAttributeID.EntityID;
                        targetMessageParameter.value = InstanceUtility.ToMessageValue(entityID);
                    
                        targetMessageParameters.Add(targetMessageParameter);
                    }
                }
                
                entityManager.SetComponentEnabled<Message>(entity, true);
            }

            return entity;
        }

        public bool Instantiate(
            double time, 
            in ComponentLookup<CopyMatrixToTransformInstanceID> copyMatrixToTransformInstanceIDs, 
            in BufferLookup<Child> children, 
            ref BufferLookup<Message> messages, 
            ref BufferLookup<MessageParameter> messageParameters, 
            ref BufferLookup<EffectStatusTarget> statusTargets, 
            ref ComponentLookup<EffectStatus> states,
            ref ComponentLookup<EffectDamage> damages,
            ref ComponentLookup<EffectTargetBuff> targetBuffs,
            ref ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers,
            ref ComponentLookup<CharacterInterpolation> characterInterpolations, 
            ref UnsafeHashMap<BuffKey, BuffValue> buffs, 
            ref EntityCommandBuffer entityManager,
            ref PrefabLoader.Writer prefabLoader, 
            ref Random random)
        {
            BuffKey buffKey;
            buffKey.name = buffName;
            buffKey.parent = parent;
            bool isBuff = !buffKey.isEmpty;
            if (isBuff && buffs.IsCreated && buffs.TryGetValue(buffKey, out var buffValue))
            {
                if (++buffValue.times < buffCapacity)
                {
                    buffValue.damageScale += buffScalePerCount;

                    EffectDamage damage;
                    damage.layerMaskAndTags = layerMaskAndTags;
                    damage.scale = buffValue.damageScale;
                    entityManager.SetComponent(buffValue.entity, damage);

                    EffectTargetBuff buff;
                    buff.times = buffValue.times;
                    buff.time = time;
                    buff.name = buffName;
                    entityManager.SetComponent(buffValue.entity, buff);

                    buffs[buffKey] = buffValue;
                }

                return true;
            }

            if (!buffName.IsEmpty && children.TryGetBuffer(parent, out var childBuffer) )
            {
                if (EffectTargetBuff.Append(
                        ref targetBuffs, 
                        childBuffer, 
                        buffName, 
                        time, 
                        buffInterval, 
                        buffCapacity, 
                        out int times, 
                        out Entity buffEntity))
                {
                    /*if (simulationEvents.TryGetBuffer(child, out var simulationEventBuffer))
                    {
                        SimulationEvent simulationEvent;
                        simulationEvent.entity = parent;
                        simulationEvent.colliderKey = ColliderKey.Empty;
                        SimulationEvent.Append(simulationEventBuffer, simulationEvent);
                        simulationEvents.SetBufferEnabled(child, true);
                    }*/

                    if (states.HasComponent(buffEntity))
                        states[buffEntity] = default;

                    if (statusTargets.TryGetBuffer(buffEntity, out var statusTargetBuffer))
                    {
                        statusTargetBuffer.Clear();
                        
                        statusTargets.SetBufferEnabled(buffEntity, true);
                    }

                    if (times < buffCapacity && 
                        buffScalePerCount > math.FLT_MIN_NORMAL && damages.TryGetComponent(buffEntity, out var damage))
                    {
                        damage.scale += buffScalePerCount;
                        damages[buffEntity] = damage;
                    }
                    
                    return true;
                }
                
                if (buffEntity != Entity.Null)
                    return true;
            }

            Entity entity = Instantiate(
                time, 
                copyMatrixToTransformInstanceIDs, 
                ref messages, 
                ref messageParameters, 
                ref physicsGraphicalInterpolationBuffers,
                ref characterInterpolations, 
                ref entityManager, 
                ref prefabLoader, 
                ref random);
            if (entity != Entity.Null)
            {
                if (isBuff)
                {
                    buffValue.entity = entity;
                    buffValue.damageScale = scale;
                    buffValue.times = 0;

                    if (!buffs.IsCreated)
                        buffs = new UnsafeHashMap<BuffKey, BuffValue>(1, Allocator.Temp);

                    buffs.Add(buffKey, buffValue);
                }

                return true;
            }

            return false;
        }
    }
    
    
    private struct Spawn
    {
        [ReadOnly]
        public ComponentLookup<EffectTarget> targets;
        
        [ReadOnly]
        public NativeArray<Parent> parents;
        
        public BufferAccessor<SimulationEvent> simulationEvents;
        //public EntityCommandBuffer.ParallelWriter entityManager;

        public bool Execute(int index)
        {
            Entity parent = parents[index].Value;
            if (!targets.HasComponent(parent) || !targets.IsComponentEnabled(parent))
                return false;
            
            SimulationEvent simulationEvent;
            simulationEvent.entity = parent;
            simulationEvent.colliderKey = ColliderKey.Empty;
            SimulationEvent.Append(simulationEvents[index], simulationEvent);

            return true;
        }
    }

    [BurstCompile]
    private struct SpawnEx : IJobChunk
    {
        [ReadOnly]
        public ComponentLookup<EffectTarget> targets;
        
        [ReadOnly]
        public BufferLookup<Child> children;

        [ReadOnly]
        public EntityTypeHandle entityType;
        
        [ReadOnly]
        public ComponentTypeHandle<Parent> parentType;
        
        public BufferTypeHandle<SimulationEvent> simulationEventType;
        
        [NativeDisableParallelForRestriction] 
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;

        public EntityCommandBuffer.ParallelWriter entityManager;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            if (chunk.Has(ref simulationEventType))
            {
                if (chunk.Has(ref parentType))
                {
                    var entityArray = chunk.GetNativeArray(entityType);

                    Spawn spawn;
                    spawn.targets = targets;
                    spawn.parents = chunk.GetNativeArray(ref parentType);
                    spawn.simulationEvents = chunk.GetBufferAccessor(ref simulationEventType);
                    //spawn.entityManager = entityManager;

                    var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
                    while (iterator.NextEntityIndex(out int i))
                    {
                        if (!spawn.Execute(i))
                            DestroyEntity(false, entityArray[i], children, ref instanceIDs, ref entityManager);
                    }

                    chunk.SetComponentEnabledForAll(ref simulationEventType, true);
                }
                else
                {
                    Entity entity;
                    var entityArray = chunk.GetNativeArray(entityType);
                    var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
                    while (iterator.NextEntityIndex(out int i))
                    {
                        entity = entityArray[i];
                        DestroyEntity(false, entity, children, ref instanceIDs, ref entityManager);
                    }
                }
            }
            else
            {
                var entityArray = chunk.GetNativeArray(entityType);
                if (useEnabledMask)
                {
                    var iterator = new ChunkEntityEnumerator(true, chunkEnabledMask, chunk.Count);
                    while (iterator.NextEntityIndex(out int i))
                        entityManager.RemoveComponent<EffectTargetBuff>(int.MaxValue - 2, entityArray[i]);
                }
                else
                    entityManager.RemoveComponent<EffectTargetBuff>(int.MaxValue - 2, entityArray);
            }
        }
    }

    [BurstCompile]
    private struct Instantiate : IJob
    {
        public double time;

        [ReadOnly] 
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;
        [ReadOnly] 
        public BufferLookup<Child> children;
        public BufferLookup<Message> messages;
        public BufferLookup<MessageParameter> messageParameters; 
        public BufferLookup<EffectStatusTarget> statusTargets;
        public ComponentLookup<EffectStatus> states;
        public ComponentLookup<EffectDamage> damages;
        public ComponentLookup<EffectTargetBuff> targetBuffs;

        public ComponentLookup<PhysicsGraphicalInterpolationBuffer> physicsGraphicalInterpolationBuffers;
        public ComponentLookup<CharacterInterpolation> characterInterpolations;
        
        public NativeQueue<DamageInstance> damageInstances;

        public PrefabLoader.Writer prefabLoader;

        public EntityCommandBuffer entityManager;

        public void Execute()
        {
            //EffectDamageParent damageParent;
            //damageParent.index = -1;

            long hash = math.aslong(time);
            var random = Random.CreateFromIndex((uint)(hash >> 32) ^ (uint)hash);
            UnsafeHashMap<BuffKey, BuffValue> buffs = default;
            DamageInstance damageInstance;
            int count = damageInstances.Count;
            for(int i = 0; i < count; ++i)
            {
                damageInstance = damageInstances.Dequeue();
                /*if (prefabLoader.TryGetOrLoadPrefabRoot(damageInstance.entityPrefabReference, out entity))
                {
                    entity = entityManager.Instantiate(entity);

                    entityManager.SetComponent(entity,
                        LocalTransform.FromPositionRotation(damageInstance.transform.pos,
                            damageInstance.transform.rot));

                    if (damageInstance.parent != Entity.Null)
                    {
                        parent.Value = damageInstance.parent;
                        entityManager.AddComponent(entity, parent);
                    }

                    if (damageInstance.entity != Entity.Null)
                    {
                        damageParent.entity = damageInstance.entity;
                        entityManager.AddComponent(entity, damageParent);
                    }

                    damage.bulletLayerMask = damageInstance.bulletLayerMask;
                    damage.scale = damageInstance.scale;
                    entityManager.AddComponent(entity, damage);
                }
                else*/
                if(!damageInstance.Instantiate(
                       time, 
                       instanceIDs, 
                       children, 
                       ref messages,
                       ref messageParameters, 
                       ref statusTargets, 
                       ref states, 
                       ref damages, 
                       ref targetBuffs,  
                       ref physicsGraphicalInterpolationBuffers, 
                       ref characterInterpolations, 
                       ref buffs, 
                       ref entityManager, 
                       ref prefabLoader, 
                       ref random))
                    damageInstances.Enqueue(damageInstance);
            }

            if (buffs.IsCreated)
                buffs.Dispose();
        }
    }

    private struct Destroy
    {
        [ReadOnly]
        public NativeArray<KinematicCharacterBody> characterBodies;

        public bool Execute(int index)
        {
            return index >= characterBodies.Length || characterBodies[index].IsGrounded;
        }
    }

    [BurstCompile]
    private struct DestroyEx : IJobChunk
    {
        [ReadOnly]
        public ComponentTypeHandle<KinematicCharacterBody> characterBodyType;

        public ComponentTypeHandle<EffectTarget> targetType;

        public ComponentTypeHandle<EffectTargetDamage> targetDamageType;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            Destroy destroy;
            destroy.characterBodies = chunk.GetNativeArray(ref characterBodyType);

            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                if (destroy.Execute(i))
                {
                    chunk.SetComponentEnabled(ref targetType, i, true);
                    chunk.SetComponentEnabled(ref targetDamageType, i, true);
                }
            }
        }
    }

    private struct Clear
    {
        //public float deltaTime;
        public double time;

        [ReadOnly]
        public NativeArray<EffectDefinitionData> instances;

        [ReadOnly] 
        public BufferAccessor<SimulationEvent> simulationEvents;

        public BufferAccessor<EffectStatusTarget> statusTargets;

        public NativeArray<EffectStatus> states;

        public bool Execute(int index)
        {
            if (index < states.Length)
            {
                var status = states[index];
                if (status.time < math.DBL_MIN_NORMAL)
                {
                    status.index = 0;

                    status.count = 0;

                    status.time = time;

                    ref var definition = ref instances[index].definition.Value;

                    if (definition.effects.Length > 0)
                    {
                        ref var effect = ref definition.effects[0];

                        status.time += effect.startTime;// - math.min(effect.time - math.FLT_MIN_NORMAL, deltaTime);
                    }

                    states[index] = status;
                }
            }

            EffectStatusTarget statusTarget;
            var statusTargets = this.statusTargets[index];
            var simulationEvents = this.simulationEvents[index];
            int numStatusTargets = statusTargets.Length;
            bool isContains;
            for (int i = 0; i < numStatusTargets; ++i)
            {
                statusTarget = statusTargets[i];
                
                isContains = false;
                foreach (var simulationEvent in simulationEvents)
                {
                    if (simulationEvent.entity == statusTarget.entity)
                    {
                        isContains = true;

                        break;
                    }
                }

                if (!isContains)
                {
                    statusTargets.RemoveAtSwapBack(i--);

                    --numStatusTargets;
                }
            }

            return numStatusTargets > 0;
        }
    }

    [BurstCompile]
    private struct ClearEx : IJobChunk
    {
        //public float deltaTime;
        public double time;

        [ReadOnly]
        public ComponentTypeHandle<EffectDefinitionData> instanceType;

        [ReadOnly] 
        public BufferTypeHandle<SimulationEvent> simulationEventType;

        public BufferTypeHandle<EffectStatusTarget> statusTargetType;

        public ComponentTypeHandle<EffectStatus> statusType;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask,
            in v128 chunkEnabledMask)
        {
            Clear clear;
            //clear.deltaTime = deltaTime;
            clear.time = time;
            clear.instances = chunk.GetNativeArray(ref instanceType);
            clear.simulationEvents = chunk.GetBufferAccessor(ref simulationEventType);
            clear.statusTargets = chunk.GetBufferAccessor(ref statusTargetType);
            clear.states = chunk.GetNativeArray(ref statusType);
            
            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                if(!clear.Execute(i))
                    chunk.SetComponentEnabled(ref statusTargetType, i, false);
            }
        }
    }

    private struct Collect
    {
        //public float deltaTime;
        public double time;

        public quaternion cameraRotation;
        
        public Random random;

        [ReadOnly]
        public BufferLookup<Message> messages;

        [ReadOnly] 
        public BufferLookup<Child> children;

        [ReadOnly] 
        public ComponentLookup<PhysicsCollider> physicsColliders;

        [ReadOnly] 
        public ComponentLookup<KinematicCharacterProperties> characterProperties;

        [ReadOnly] 
        public ComponentLookup<CameraRotation> cameraRotations;

        [ReadOnly]
        public ComponentLookup<EffectTarget> targets;

        [ReadOnly]
        public ComponentLookup<EffectTargetDamageScale> targetDamageScales;

        [ReadOnly]
        public ComponentLookup<EffectDamageParent> damageParentMap;

        [ReadOnly] 
        public ComponentLookup<EffectDamage> damages;

        [ReadOnly] 
        public ComponentLookup<EffectRage> rages;

        [ReadOnly]
        public NativeArray<Entity> entityArray;

        [ReadOnly]
        public NativeArray<EffectDamageParent> damageParents;

        [ReadOnly]
        public NativeArray<EffectDefinitionData> instances;

        [ReadOnly] 
        public NativeArray<SimulationCollision> simulationCollisions;

        [ReadOnly] 
        public BufferAccessor<SimulationEvent> simulationEvents;

        [ReadOnly] 
        public BufferAccessor<EffectPrefab> prefabs;

        [ReadOnly] 
        public BufferAccessor<EffectMessage> inputMessages;

        public BufferAccessor<EffectStatusTarget> statusTargets;

        public NativeArray<EffectStatus> states;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetDamage> targetDamages;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetHP> targetHPs;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetLevel> targetLevels;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<DelayDestroy> delayDestroies;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<DropToDamage> dropToDamages;

        [NativeDisableParallelForRestriction] 
        public ComponentLookup<KinematicCharacterBody> characterBodies;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<MiniSpringboardLaunchState> springboardLaunchStates;

        [ReadOnly]
        public ComponentLookup<MiniSpringboardSource> springboardSources;

        [NativeDisableParallelForRestriction] 
        public ComponentLookup<LocalToWorld> localToWorlds;

        [NativeDisableParallelForRestriction] 
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;

        [NativeDisableParallelForRestriction] 
        public BufferLookup<EffectDamageStatistic> damageStatistics;

        public BufferLookupBuffer<Message>.ParallelWriter outputMessages;

        public EntityCommandBuffer.ParallelWriter entityManager;
        
        //public PrefabLoader.ParallelWriter prefabLoader;
        
        public NativeQueue<DamageInstance>.ParallelWriter damageInstances;

        public EnabledFlags Execute(int index)
        {
            var status = states[index];
            if (status.time > time)
                return 0;
            
            ref var definition = ref instances[index].definition.Value;
            int numEffects = definition.effects.Length;
            if (status.index >= numEffects)
                return 0;

            EnabledFlags enabledFlags = 0;
            ref var effect = ref definition.effects[status.index];
            if (status.time > math.DBL_MIN_NORMAL)
            {
                bool result = true;
                int resultCount = 0, entityCount = 0;
                if (effect.time > math.FLT_MIN_NORMAL)
                {
                    resultCount = time > status.time ? (int)math.ceil((time - status.time) / effect.time) : 1;
                    resultCount = effect.count > 0 ? math.min(resultCount, effect.count - status.count) : resultCount;
                    result = resultCount > 0;
                    if (!result)
                        resultCount = 1;
                    /*if (resultCount < 1)
                        return 0;

                    result = (effect.count > 0 ? math.min(resultCount, effect.count - status.count) : resultCount) >
                             (int)math.ceil((time - status.time - math.min(effect.time - math.FLT_MIN_NORMAL, deltaTime)) / effect.time);*/
                }
                
                var prefabs = index < this.prefabs.Length ? this.prefabs[index] : default;
                Entity entity = entityArray[index];

                var inputMessages = index < this.inputMessages.Length ? this.inputMessages[index] : default;
                
                if (!EffectDamageParent.TryGetComponent(
                        entity,
                        damageParentMap,
                        damages,
                        out EffectDamage instanceDamage, 
                        out _))
                    instanceDamage.scale = 1.0f;
                
                EffectDamageParent instanceDamageParent;
                if (index < damageParents.Length)
                    instanceDamageParent = damageParents[index].GetRoot(damageParentMap/*, damages*/);
                else
                {
                    instanceDamageParent.index = -1;
                    instanceDamageParent.entity = entity;
                }

                if (result)
                    result = !dropToDamages.HasComponent(entity) || !dropToDamages.IsComponentEnabled(entity);

                int damageLayerMask = 0;
                LocalToWorld source = localToWorlds[entity];
                var statusTargets = this.statusTargets[index];
                if (result)
                {
                    targets.TryGetComponent(instanceDamageParent.entity, out var target);
                    rages.TryGetComponent(instanceDamageParent.entity, out var rage);

                    var targetHP = targetHPs.GetRefRWOptional(instanceDamageParent.entity);

                    Entity messageEntity = messages.HasBuffer(entity)
                        ? entity
                        : (instanceDamageParent.entity != entity &&
                           messages.HasBuffer(instanceDamageParent.entity)
                            ? instanceDamageParent.entity
                            : Entity.Null);
                    var simulationEvents = this.simulationEvents[index];
                    EffectTarget targetInstance;
                    EffectTargetDamageScale targetDamageScale;
                    EffectStatusTarget statusTarget;
                    PhysicsCollider physicsCollider;
                    RefRW<KinematicCharacterBody> characterBody;
                    EffectMessage inputMessage;
                    Message outputMessage;
                    //MessageParameter messageParameter;
                    //Entity instance;
                    LocalToWorld destination;
                    quaternion cameraRotation;
                    float3 forceResult, force;
                    float delayDestroyTime,
                        mass,
                        damageScale, 
                        lengthSQ;
                    int totalCount = 0, 
                        totalDamageValue = 0, 
                        totalDamageValueClamp = 0, 
                        damageValue,
                        damageValueImmunized, 
                        damageValueSum, 
                        damageValueResult, 
                        //dropDamageValue, 
                        belongsTo = physicsColliders.TryGetComponent(entity, out physicsCollider) &&
                                    physicsCollider.Value.IsCreated
                            ? (int)physicsCollider.Value.Value.GetCollisionFilter().BelongsTo
                            : -1,
                        targetBelongsTo,
                        numMessageIndices,
                        numDamageIndices,
                        damageIndex,
                        i;
                    bool isResult, isContains;
                    foreach (var simulationEvent in simulationEvents)
                    {
                        isContains = false;
                        foreach (var temp in statusTargets)
                        {
                            if (temp.entity == simulationEvent.entity)
                            {
                                isContains = true;

                                break;
                            }
                        }

                        if (isContains)
                            continue;

                        targetBelongsTo = physicsColliders.TryGetComponent(simulationEvent.entity, out physicsCollider) &&
                                          physicsCollider.Value.IsCreated
                            ? (int)physicsCollider.Value.Value.GetCollisionFilter(simulationEvent.colliderKey).BelongsTo
                            : -1;
                        damageIndex = -1;
                        numDamageIndices = effect.damageIndices.Length;
                        for (i = 0; i < numDamageIndices; ++i)
                        {
                            damageIndex = effect.damageIndices[i];
                            ref var damageTemp = ref definition.damages[damageIndex];
                            //layerMask = definition.damages[damageIndex].layerMask;
                            if ((damageTemp.layerMask == 0 || (damageTemp.layerMask & targetBelongsTo) != 0) &&
                                damageTemp.layerMaskAndTags.BelongsTo(instanceDamage.layerMaskAndTags))
                                break;
                        }

                        if (i == numDamageIndices)
                            continue;

                        ref var damage = ref definition.damages[damageIndex];

                        isResult = false;

                        if (!localToWorlds.TryGetComponent(simulationEvent.entity, out destination))
                            destination.Value = float4x4.identity;

                        characterBody = characterBodies.GetRefRWOptional(simulationEvent.entity);
                        if (targetDamages.HasComponent(simulationEvent.entity))
                        {
                            //++times;

                            damageScale = 1.0f + rage.value * damage.rageDamageMultiplier + (target.shield > 0 ? damage.shieldDamageMultiplier : 0.0f);
                            //damageScale = damageScale > math.FLT_MIN_NORMAL ? damageScale : 1.0f;
                            damageScale *= instanceDamage.scale;
                            
                            damageValue = ComputeDamage(damage.value, damageScale, ref random);

                            damageValueImmunized = ComputeDamage(damage.valueImmunized, damageScale, ref random);

                            damageValueSum = damageValue + damageValueImmunized;

                            if (targets.TryGetComponent(simulationEvent.entity, out targetInstance))
                            {
                                targetInstance.Update(time, 0.0f);

                                targetInstance.hp = math.max(targetInstance.hp, 0);
                            }

                            if (!targetDamageScales.TryGetComponent(simulationEvent.entity, out targetDamageScale))
                                targetDamageScale.value = 1.0f;
                            
                            ref var targetDamage = ref targetDamages.GetRefRW(simulationEvent.entity).ValueRW;

                            isResult = damageValue != 0 || damageValueImmunized != 0;
                            if (isResult)
                            {
                                damageValueResult = damageValueSum;//(int)math.round(damageValueSum * targetDamageScale.value);
                                
                                if (math.abs(damage.hpMultiplier) > math.FLT_MIN_NORMAL &&
                                    targetHP.IsValid)
                                {
                                    damageValueSum = ComputeDamage(damageValueSum, damage.hpMultiplier, ref random);

                                    targetHP.ValueRW.Add(damageValueSum, 0, damage.messageLayerMask);
                                }

                                targetDamage.Add(damageValue, damageValueImmunized, belongsTo, damage.messageLayerMask);
                                targetDamages.SetComponentEnabled(simulationEvent.entity, true);

                                totalDamageValue += (int)math.round(damageValueResult * targetDamageScale.value);
                                damageValue =
                                    (int)math.round(
                                        ((targetInstance.immunizedTime > 0.0f ? 0.0f : damageValue) +
                                         damageValueImmunized) * targetDamageScale.value);
                                damageValue = math.min(damageValue, targetInstance.hp);
                                totalDamageValueClamp += damageValue;
                                targetInstance.hp -= damageValue;
                            }
                            else
                                damageValueResult = 0;

                            if (characterBody.IsValid)
                            {
                                damageValue = ComputeDamage(damage.valueToDrop, damageScale, ref random);

                                if (damageValue != 0 && dropToDamages.HasComponent(simulationEvent.entity))
                                {
                                    isResult = true;

                                    if (math.abs(damage.hpMultiplier) > math.FLT_MIN_NORMAL &&
                                        targetHP.IsValid)
                                    {
                                        damageValueSum = ComputeDamage(damageValue, damage.hpMultiplier, ref random);
                                    
                                        targetHP.ValueRW.Add(damageValueSum, 0, damage.messageLayerMask);
                                    }
                                    
                                    ref var dropToDamage = ref dropToDamages.GetRefRW(simulationEvent.entity).ValueRW;

                                    dropToDamage.Add(damageValue, 0, belongsTo, damage.messageLayerMask);

                                    dropToDamage.isGrounded = characterBody.ValueRO.IsGrounded;

                                    dropToDamages.SetComponentEnabled(simulationEvent.entity, true);
                                    
                                    damageValue = (int)math.round(damageValue * targetDamageScale.value);
                                    totalDamageValue += damageValue;
                                    totalDamageValueClamp += math.min(damageValue, targetInstance.hp);
                                }
                            }

                            //if (result)
                                ++totalCount;
                        }
                        else
                            damageValueResult = 0;

                        if (characterBody.IsValid)
                        {
                            ref var characterBodyRW = ref characterBody.ValueRW;
                            if (!characterBodyRW.IsGrounded)
                            {
                                //弹板
                                if (!isResult && (damage.entityLayerMask != 0 && (damage.entityLayerMask & targetBelongsTo) != 0))
                                    continue;
                            }
                            else if (damage.explosion > math.FLT_MIN_NORMAL ||
                                     damage.spring > math.FLT_MIN_NORMAL)
                            {
                                forceResult = float3.zero;
                                if ( /*effect.suction > math.FLT_MIN_NORMAL || */damage.explosion > math.FLT_MIN_NORMAL)
                                {
                                    force = destination.Position - source.Position;
                                    force -= math.project(force, characterBodyRW.GroundingUp);
                                    lengthSQ = math.lengthsq(force);
                                    if (lengthSQ > math.FLT_MIN_NORMAL)
                                    {
                                        forceResult += force * math.rsqrt(lengthSQ) * damage.explosion;

                                        //result.force -= force * effect.suction;
                                    }
                                }

                                if (damage.spring > math.FLT_MIN_NORMAL)
                                    forceResult += characterBodyRW.GroundingUp * damage.spring;

                                if (math.lengthsq(forceResult) > math.FLT_MIN_NORMAL)
                                {
                                    forceResult = math.rotate(source.Value, forceResult);

                                    mass = characterProperties.HasComponent(simulationEvent.entity)
                                        ? characterProperties[simulationEvent.entity].Mass
                                        : 0;
                                    if (mass > math.FLT_MIN_NORMAL)
                                    {
                                        forceResult /= mass;
                                        CharacterControlUtilities.StandardJump(
                                            ref characterBodyRW,
                                            forceResult,
                                            true,
                                            MathUtilities.ClampToMaxLength(forceResult, 1.0f));

                                        if (damage.spring > math.FLT_MIN_NORMAL &&
                                            springboardSources.HasComponent(entity) &&
                                            springboardLaunchStates.HasComponent(simulationEvent.entity))
                                        {
                                            springboardLaunchStates[simulationEvent.entity] =
                                                new MiniSpringboardLaunchState { isFromSpringboard = true, hasSetSpeed=false };
                                        }
                                    }

                                    isResult = true;
                                }
                            }
                        }

                        damageLayerMask |= targetBelongsTo;

                        cameraRotation = cameraRotations.HasComponent(simulationEvent.entity)
                            ? cameraRotations[simulationEvent.entity].value
                            : this.cameraRotation;
                        __Drop(
                            targetBelongsTo, 
                            cameraRotation, 
                            math.RigidTransform(destination.Value),
                            simulationEvent.entity,
                            instanceDamage,
                            instanceDamageParent,
                            inputMessages, 
                            prefabs,
                            ref damageInstances,
                            //ref entityManager, 
                            //ref prefabLoader,
                            ref definition.buffs, 
                            ref damage.prefabs, 
                            ref random);

                        if (damage.entityLayerMask == 0 || (damage.entityLayerMask & targetBelongsTo) != 0)
                            ++entityCount;

                        statusTarget.entity = simulationEvent.entity;
                        statusTargets.Add(statusTarget);

                        enabledFlags |= EnabledFlags.StatusTarget;

                        if (isResult)
                        {
                            if (/*math.abs(damage.goldMultiplier) > math.FLT_MIN_NORMAL && */targetLevels.HasComponent(simulationEvent.entity))
                            {
                                targetLevels.GetRefRW(simulationEvent.entity).ValueRW.goldMultiplier =
                                    damage.goldMultiplier;
                                //ref var targetLevel = ref targetLevels.GetRefRW(simulationEvent.entity).ValueRW;
                                //int gold = targetLevel.gold;
                                //gold = ComputeDamage(gold, damage.goldMultiplier, ref random) - gold;

                                //Interlocked.Add(ref targetLevel.gold, gold);
                            }
                            
                            if (delayDestroies.HasComponent(simulationEvent.entity))
                            {
                                delayDestroyTime = damage.delayDestroyTime; // * damageScale;
                                if (math.abs(delayDestroyTime) > math.FLT_MIN_NORMAL)
                                {
                                    Math.InterlockedAdd(
                                        ref delayDestroies.GetRefRW(simulationEvent.entity).ValueRW.time,
                                        delayDestroyTime);
                                    
                                    delayDestroies.SetComponentEnabled(simulationEvent.entity, true);
                                }
                            }
                        }

                        numMessageIndices = damage.messageIndices.Length;
                        for (i = 0; i < numMessageIndices; ++i)
                        {
                            inputMessage = inputMessages[damage.messageIndices[i]];
                            outputMessage.key = random.NextInt();
                            outputMessage.name = inputMessage.name;
                            outputMessage.value = inputMessage.value;

                            enabledFlags |= EnabledFlags.Message;

                            outputMessages.Enqueue(messageEntity, outputMessage, BufferLookupBufferOpcode.Enabled);
                        }
                    }

                    if (totalDamageValue != 0)
                        EffectDamageStatistic.Add(
                            totalCount,
                            totalDamageValue,
                            totalDamageValueClamp, 
                            instanceDamageParent,
                            damageParentMap,
                            ref damageStatistics);
                }

                double endTime = status.count > 0 ? status.time - (status.count - 1) * effect.time : status.time;
                bool isEnd = effect.endTime > math.FLT_MIN_NORMAL &&
                             effect.endTime < (float)(time - endTime);
                resultCount = resultCount > 0 ? resultCount : entityCount;
                if (resultCount > 0 || isEnd)
                {
                    var transform = math.RigidTransform(source.Value);
                    var cameraRotation = cameraRotations.HasComponent(entity)
                        ? cameraRotations[entity].value
                        : this.cameraRotation;
                    
                    int count = resultCount + status.count;
                    if (!isEnd && (count < effect.count || effect.count < 1))
                    {
                        if(effect.time > math.FLT_MIN_NORMAL)
                            statusTargets.Clear();

                        status.time += (count - status.count) * effect.time;
                        status.count = count;
                    }
                    else
                    {
                        if (isEnd)
                        {
                            resultCount = math.min(resultCount, effect.count - status.count);

                            status.time = endTime + effect.endTime;
                        }
                        else
                        {
                            resultCount = effect.count - status.count;

                            status.time += resultCount * effect.time;
                        }

                        if (status.time > time)
                            status.count = effect.count;
                        else
                        {
                            status.count = 0;

                            if (++status.index == numEffects)
                            {
                                if (index < simulationCollisions.Length)
                                {
                                    var closestHit = simulationCollisions[index].closestHit;
                                    if (closestHit.Entity != Entity.Null)
                                    {
                                        transform = math.RigidTransform(
                                            math.mul(Math.FromToRotation( math.mul(transform.rot, math.up()), closestHit.SurfaceNormal), transform.rot),
                                            closestHit.Position);

                                        source.Value = math.float4x4(transform);

                                        localToWorlds[entity] = source;
                                    }
                                }

                                __Drop(
                                    damageLayerMask, 
                                    cameraRotation,
                                    transform,
                                    entity, 
                                    instanceDamage,
                                    instanceDamageParent,
                                    inputMessages, 
                                    prefabs,
                                    ref damageInstances,
                                    //ref entityManager,
                                    //ref prefabLoader,
                                    ref definition.buffs,
                                    ref definition.prefabs,
                                    ref random);
                                
                                DestroyEntity(false, entity, children, ref instanceIDs, ref entityManager);

                                enabledFlags |= EnabledFlags.Destroyed;
                            }
                            else
                            {
                                statusTargets.Clear();

                                status.time += definition.effects[status.index].startTime;
                            }
                        }
                    }

                    for (int i = 0; i < resultCount; ++i)
                        __Drop(
                            damageLayerMask, 
                            cameraRotation, 
                            transform,
                            entity,
                            instanceDamage,
                            instanceDamageParent,
                            inputMessages, 
                            prefabs,
                            ref damageInstances,
                            //ref entityManager, 
                            //ref prefabLoader,
                            ref definition.buffs, 
                            ref effect.prefabs, 
                            ref random);
                }
            }
            else
                status.time = time + effect.startTime;

            states[index] = status;

            return enabledFlags;
        }
    }

    [BurstCompile]
    private struct CollectEx : IJobChunk
    {
        //public float deltaTime;
        public double time;

        public quaternion cameraRotation;

        [ReadOnly]
        public BufferLookup<Message> messages;

        [ReadOnly] 
        public BufferLookup<Child> children;

        [ReadOnly] 
        public ComponentLookup<PhysicsCollider> physicsColliders;

        [ReadOnly] 
        public ComponentLookup<KinematicCharacterProperties> characterProperties;

        [ReadOnly] 
        public ComponentLookup<CameraRotation> cameraRotations;

        [ReadOnly]
        public ComponentLookup<EffectTarget> targets;

        [ReadOnly]
        public ComponentLookup<EffectTargetDamageScale> targetDamageScales;

        [ReadOnly]
        public ComponentLookup<EffectDamageParent> damageParents;

        [ReadOnly] 
        public ComponentLookup<EffectDamage> damages;

        [ReadOnly] 
        public ComponentLookup<EffectRage> rages;

        [ReadOnly] 
        public EntityTypeHandle entityType;

        [ReadOnly]
        public ComponentTypeHandle<EffectDamageParent> damageParentType;

        [ReadOnly]
        public ComponentTypeHandle<EffectDefinitionData> instanceType;

        [ReadOnly] 
        public ComponentTypeHandle<SimulationCollision> simulationCollisionType;

        [ReadOnly] 
        public BufferTypeHandle<SimulationEvent> simulationEventType;

        [ReadOnly] 
        public BufferTypeHandle<EffectPrefab> prefabType;

        [ReadOnly] 
        public BufferTypeHandle<EffectMessage> inputMessageType;

        public BufferTypeHandle<EffectStatusTarget> statusTargetType;

        public ComponentTypeHandle<EffectStatus> statusType;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetDamage> targetDamages;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetHP> targetHPs;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<EffectTargetLevel> targetLevels;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<DelayDestroy> delayDestroies;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<DropToDamage> dropToDamages;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<KinematicCharacterBody> characterBodies;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<MiniSpringboardLaunchState> springboardLaunchStates;

        [ReadOnly]
        public ComponentLookup<MiniSpringboardSource> springboardSources;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<LocalToWorld> localToWorlds;

        [NativeDisableParallelForRestriction] 
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;

        [NativeDisableParallelForRestriction]
        public BufferLookup<EffectDamageStatistic> damageStatistics;

        public BufferLookupBuffer<Message>.ParallelWriter outputMessages;

        public EntityCommandBuffer.ParallelWriter entityManager;

        public NativeQueue<DamageInstance>.ParallelWriter damageInstances;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            ulong hash = math.asulong(time);
            
            Collect collect;
            //collect.deltaTime = deltaTime;
            collect.time = time;
            collect.random = Random.CreateFromIndex((uint)hash ^ (uint)(hash >> 32) ^ (uint)unfilteredChunkIndex);
            collect.cameraRotation = cameraRotation;
            collect.messages = messages;
            collect.children = children;
            collect.physicsColliders = physicsColliders;
            collect.characterProperties = characterProperties;
            collect.cameraRotations = cameraRotations;
            collect.targets = targets;
            collect.targetDamageScales = targetDamageScales;
            collect.damageParentMap = damageParents;
            collect.damages = damages;
            collect.rages = rages;
            collect.entityArray = chunk.GetNativeArray(entityType);
            collect.damageParents = chunk.GetNativeArray(ref damageParentType);
            collect.instances = chunk.GetNativeArray(ref instanceType);
            collect.simulationCollisions = chunk.GetNativeArray(ref simulationCollisionType);
            collect.simulationEvents = chunk.GetBufferAccessor(ref simulationEventType);
            collect.prefabs = chunk.GetBufferAccessor(ref prefabType);
            collect.inputMessages = chunk.GetBufferAccessor(ref inputMessageType);
            collect.statusTargets = chunk.GetBufferAccessor(ref statusTargetType);
            collect.states = chunk.GetNativeArray(ref statusType);
            collect.targetDamages = targetDamages;
            collect.targetHPs = targetHPs;
            collect.targetLevels = targetLevels;
            collect.delayDestroies = delayDestroies;
            collect.dropToDamages = dropToDamages;
            collect.characterBodies = characterBodies;
            collect.springboardLaunchStates = springboardLaunchStates;
            collect.springboardSources = springboardSources;
            collect.localToWorlds = localToWorlds;
            collect.instanceIDs = instanceIDs;
            collect.damageStatistics = damageStatistics;
            collect.outputMessages = outputMessages;
            collect.entityManager = entityManager;
            //collect.prefabLoader = prefabLoader;
            collect.damageInstances = damageInstances;

            EnabledFlags enabledFlags;
            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                enabledFlags = collect.Execute(i);
                if((enabledFlags & EnabledFlags.Destroyed) == EnabledFlags.Destroyed)
                    chunk.SetComponentEnabled(ref statusType, i, false);
                
                //if((enabledFlags & EnabledFlags.Message) == EnabledFlags.Message)
                //    chunk.SetComponentEnabled(ref outputMessageType, i, true);
                
                if((enabledFlags & EnabledFlags.StatusTarget) == EnabledFlags.StatusTarget)
                    chunk.SetComponentEnabled(ref statusTargetType, i, true);
            }
        }
    }

    private struct Apply
    {
        public bool isRemote;
        public bool isFallToDestroy;
        
        public float deltaTime;
        
        public double time;

        public quaternion cameraRotation;

        public Random random;
        
        [NativeDisableParallelForRestriction]
        public RefRW<LevelStatus> levelStatus;

        [ReadOnly] 
        public ComponentLookup<EffectDamage> damages;

        [ReadOnly]
        public ComponentLookup<EffectDamageParent> damageParentMap;

        [ReadOnly]
        public BufferLookup<Child> children;

        [ReadOnly] 
        public BufferAccessor<EffectPrefab> prefabs;

        [ReadOnly]
        public BufferAccessor<EffectMessage> inputMessages;

        [ReadOnly]
        public BufferAccessor<EffectTargetMessage> targetMessages;

        [ReadOnly]
        public NativeArray<Entity> entityArray;

        [ReadOnly]
        public NativeArray<LocalToWorld> localToWorlds;

        [ReadOnly]
        public NativeArray<KinematicCharacterBody> characterBodies;

        [ReadOnly]
        public NativeArray<CameraRotation> cameraRotations;

        [ReadOnly]
        public NativeArray<EffectDefinitionData> instances;

        [ReadOnly]
        public NativeArray<EffectDamageParent> damageParents;

        [ReadOnly] 
        public NativeArray<EffectTargetData> targetInstances;

        [ReadOnly] 
        public NativeArray<EffectTargetLevel> targetLevels;

        [ReadOnly] 
        public NativeArray<EffectTargetDamageScale> targetDamageScales;

        [ReadOnly]
        public NativeArray<EffectTargetImmunityDefinitionData> targetImmunities;

        public NativeArray<EffectTargetImmunityStatus> targetImmunityStates;

        public NativeArray<EffectTargetDamage> targetDamages;

        public NativeArray<EffectTargetHP> targetHPs;

        public NativeArray<EffectTarget> targets;

        public NativeArray<ThirdPersionCharacterGravityFactor> characterGravityFactors;

        public NativeArray<DelayDestroy> delayDestroys;

        public BufferAccessor<DelayTime> delayTimes;

        public BufferAccessor<Message> outputMessages;

        public BufferAccessor<MessageParameter> messageParameters;

        public BufferAccessor<RemoteEffectTargetDamage> targetDamageRemotes;

        //public BufferAccessor<RemoteEffectTargetHP> targetHPRemotes;

        [NativeDisableParallelForRestriction] 
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;

        public EntityCommandBuffer.ParallelWriter entityManager;

        public PrefabLoader.ParallelWriter prefabLoader;

        public NativeQueue<DamageInstance>.ParallelWriter damageInstances;

        public EnabledFlags Execute(int index)
        {
            EnabledFlags result = 0;
            var target = targets[index];
            target.Update(time, deltaTime);
            
            var targetDamage = targetDamages[index];
            var targetHP = targetHPs[index];

            /*if (index < targetHPRemotes.Length && !targetHP.isEmpty)
            {
                RemoteEffectTargetHP targetHPRemote;
                targetHPRemote.value = targetHP;
                targetHPRemotes[index].Add(targetHPRemote);
            }*/
            
            bool isVincible = target.invincibleTime < 0.0f;
            if (isFallToDestroy ||
                isVincible && 
                (isRemote ||
                 targetHP.value != 0 ||
                 targetHP.shield != 0 ||
                 targetDamage.value != 0 ||
                 targetDamage.valueImmunized != 0 &&
                 target.immunizedTime < 0.0f))
            {
                var origin = target;
                var targetInstance = targetInstances[index];
                int damage, damageLayerMask, messageLayerMask;
                bool isShieldDirty = false, isHPDirty = false;
                if (isFallToDestroy)
                {
                    damage = 0;

                    damageLayerMask = 0;

                    messageLayerMask = 0;
                }
                else if (target.hp > 0)
                {
                    damage = (int)math.ceil(
                        (targetDamage.value + (target.immunizedTime > 0.0f ? 0.0f : targetDamage.valueImmunized)) *
                        (index < targetDamageScales.Length
                            ? targetDamageScales[index].value
                            : 1.0f));
                    if (damage < targetHP.shield)
                    {
                        target.shield += targetHP.shield - damage;

                        damage = 0;

                        isShieldDirty = true;
                    }
                    else
                    {
                        damage -= targetHP.shield;

                        isShieldDirty = targetHP.shield != 0;
                    }

                    if (damage < targetHP.value)
                    {
                        isHPDirty = true;

                        damageLayerMask = 0; //targetHP.layerMask;
                        messageLayerMask = 0; //targetHP.messageLayerMask;

                        targetHP.value -= damage;

                        target.hp += targetHP.value;

                        damage = 0;
                    }
                    else
                    {
                        damageLayerMask = targetDamage.layerMask;
                        messageLayerMask = targetDamage.messageLayerMask;

                        if (damage > 0 && index < targetImmunityStates.Length)
                        {
                            bool isImmunity;
                            var targetImmunityStatus = targetImmunityStates[index];
                            if (targetImmunityStatus.damage > damage || targetImmunityStatus.times > 0)
                            {
                                if (targetImmunityStatus.damage > damage)
                                    targetImmunityStatus.damage -= damage;
                                else if (targetImmunityStatus.damage > 0)
                                {
                                    damage = targetImmunityStatus.damage;

                                    targetImmunityStatus.damage = 0;
                                }

                                if (targetImmunityStatus.times > 0)
                                    --targetImmunityStatus.times;

                                isImmunity = true;
                            }
                            else
                                isImmunity = false;

                            if (targetImmunityStatus.damage == 0 &&
                                targetImmunityStatus.times == 0 &&
                                index < targetImmunities.Length)
                            {
                                ref var definition = ref targetImmunities[index].definition.Value;
                                while (definition.immunities.Length > targetImmunityStatus.index)
                                {
                                    ref var immunity =
                                        ref definition.immunities[targetImmunityStatus.index];

                                    if (isImmunity)
                                    {
                                        if (immunity.time > math.FLT_MIN_NORMAL)
                                        {
                                            target.immunizedTime = immunity.time;

                                            result |= EnabledFlags.Invincible;
                                        }

                                        ++targetImmunityStatus.count;
                                    }

                                    if (immunity.count == 0 ||
                                        immunity.count > targetImmunityStatus.count)
                                    {
                                        targetImmunityStatus.damage = immunity.damage;
                                        targetImmunityStatus.times = immunity.times;

                                        if (!isImmunity)
                                        {
                                            if (targetImmunityStatus.damage > damage)
                                                targetImmunityStatus.damage -= damage;
                                            else if (targetImmunityStatus.damage > 0)
                                            {
                                                damage = targetImmunityStatus.damage;

                                                targetImmunityStatus.damage = 0;
                                            }

                                            if (targetImmunityStatus.times > 0)
                                                --targetImmunityStatus.times;

                                            isImmunity = targetImmunityStatus.damage == 0 &&
                                                         targetImmunityStatus.times == 0;

                                            if (isImmunity)
                                                continue;
                                        }

                                        break;
                                    }

                                    targetImmunityStatus.count = 0;
                                    ++targetImmunityStatus.index;
                                }
                            }

                            targetImmunityStates[index] = targetImmunityStatus;
                        }

                        if (damage > 0)
                        {
                            if (target.shield > damage)
                            {
                                target.shield -= damage;

                                isShieldDirty = true;
                            }
                            else
                            {
                                if (target.shield != 0)
                                    isShieldDirty = true;

                                damage -= target.shield;
                                target.shield = 0;

                                if (target.hp > 0)
                                {
                                    if (damage != 0)
                                        isHPDirty = true;

                                    target.hp += -damage;
                                }
                                else
                                    damage = 0;
                            }
                        }
                    }

                    var targetDamageRemotes = index < this.targetDamageRemotes.Length
                        ? this.targetDamageRemotes[index]
                        : default;
                    if (targetDamageRemotes.IsCreated)
                    {
                        if (isRemote)
                        {
                            if (isVincible && targetDamageRemotes.Length > 0)
                            {
                                var targetDamageRemote = targetDamageRemotes[0];
                                target.hp = targetDamageRemote.hp;
                                target.shield = targetDamageRemote.shield;
                                damageLayerMask = targetDamageRemote.layerMask;
                                messageLayerMask = targetDamageRemote.messageLayerMask;

                                targetDamageRemotes.RemoveAt(0);

                                isHPDirty = target.hp != origin.hp;
                                isShieldDirty = target.shield != origin.shield;
                            }
                            else
                            {
                                target = origin;

                                isHPDirty = false;
                                isShieldDirty = false;
                            }
                        }
                        else
                        {
                            RemoteEffectTargetDamage targetDamageRemote;
                            targetDamageRemote.hp = target.hp;
                            targetDamageRemote.shield = target.shield;
                            targetDamageRemote.layerMask = damageLayerMask;
                            targetDamageRemote.messageLayerMask = messageLayerMask;
                            targetDamageRemotes.Add(targetDamageRemote);
                        }
                    }

                }
                else
                {
                    isHPDirty = true;

                    target.hp = targetHP.value;

                    if (targetInstance.recoveryInvincibleTime > math.FLT_MIN_NORMAL)
                    {
                        target.invincibleTime = targetInstance.recoveryInvincibleTime;
                        result |= EnabledFlags.Invincible;
                    }

                    result |= EnabledFlags.Recovery;

                    messageLayerMask = 0; //targetHP.messageLayerMask;

                    damageLayerMask = 0;

                    damage = 0;
                }

                float delayTime = 0.0f, deadTime = 0.0f;
                var cameraRotation = index < cameraRotations.Length
                    ? cameraRotations[index].value
                    : this.cameraRotation;
                Message message;
                var messages = index < outputMessages.Length ? outputMessages[index] : default;
                if (index < targetMessages.Length &&
                    ((targetHP.value != 0 || targetHP.shield != 0) /* && targetHP.messageLayerMask != 0*/ ||
                     damage != 0 || messageLayerMask != 0))
                {
                    float3 position = localToWorlds[index].Position;
                    var randomSelector = new RandomSelector(ref random);
                    Entity messageReceiver;
                    MessageParameter messageParameter;
                    var messageParameters = index < this.messageParameters.Length
                        ? this.messageParameters[index]
                        : default;
                    var targetMessages = this.targetMessages[index];
                    foreach (var targetMessage in targetMessages)
                    {
                        if (targetMessage.layerMask == 0 || targetMessage.layerMask == ~0u ||
                            (targetMessage.layerMask & (targetHP.messageLayerMask | messageLayerMask)) != 0)
                        {
                            if (!randomSelector.Select(ref random, targetMessage.chance))
                                continue;

                            if (targetMessage.deadTime > math.FLT_MIN_NORMAL)
                            {
                                if (target.hp > 0)
                                    continue;

                                deadTime = targetMessage.deadTime; ////math.max(deadTime, targetMessage.deadTime);
                            }

                            delayTime = math.max(delayTime, targetMessage.delayTime);

                            message.key = random.NextInt();
                            message.name = targetMessage.messageName;
                            message.value = targetMessage.messageValue;

                            if (!targetMessage.entityPrefabReference.Equals(default))
                            {
                                if (prefabLoader.TryGetOrLoadPrefabRoot(
                                        targetMessage.entityPrefabReference, out messageReceiver))
                                {
                                    messageReceiver = entityManager.Instantiate(0, messageReceiver);

                                    if (!targetMessage.messageName.IsEmpty)
                                    {
                                        entityManager.SetBuffer<Message>(1, messageReceiver).Add(message);
                                        entityManager.SetComponentEnabled<Message>(1, messageReceiver, true);

                                        messageParameter.messageKey = message.key;
                                        messageParameter.value = -damage;
                                        messageParameter.id = (int)EffectAttributeID.Damage;
                                        entityManager.SetBuffer<MessageParameter>(1, messageReceiver)
                                            .Add(messageParameter);
                                    }

                                    entityManager.SetComponent(1, messageReceiver,
                                        LocalTransform.FromPositionRotation(position,
                                            cameraRotation));
                                }
                            }
                            else if (messages.IsCreated)
                            {
                                messages.Add(message);

                                if (messageParameters.IsCreated)
                                {
                                    messageParameter.messageKey = message.key;

                                    if ((targetMessage.layerMask & messageLayerMask) != 0)
                                    {
                                        messageParameter.value = -damage;
                                        messageParameter.id = (int)EffectAttributeID.Damage;
                                        messageParameters.Add(messageParameter);
                                    }

                                    if (isHPDirty)
                                    {
                                        messageParameter.value = target.hp;
                                        messageParameter.id = (int)EffectAttributeID.HP;
                                        messageParameters.Add(messageParameter);
                                    }

                                    if (isShieldDirty)
                                    {
                                        messageParameter.value = target.shield;
                                        messageParameter.id = (int)EffectAttributeID.Shield;
                                        messageParameters.Add(messageParameter);
                                    }
                                }

                                result |= EnabledFlags.Message;
                            }
                        }
                    }
                }

                targetHP = default;
                if (target.hp > 0 && !isFallToDestroy)
                {
                    if (delayTime > math.FLT_MIN_NORMAL)
                    {
                        var delayTimes = index < this.delayTimes.Length ? this.delayTimes[index] : default;
                        DelayTime.Append(ref delayTimes, time, delayTime);
                    }
                }
                else
                {
                    if (deadTime > math.FLT_MIN_NORMAL)
                    {
                        result |= EnabledFlags.Die;

                        Entity entity = entityArray[index];

                        DelayDestroy delayDestroy;
                        delayDestroy.startTime = time;
                        delayDestroy.time = deadTime;
                        if (index < delayDestroys.Length)
                            delayDestroys[index] = delayDestroy;
                        else
                            entityManager.AddComponent(1, entity, delayDestroy);

                        entityManager.RemoveComponent<PhysicsCollider>(0, entity);

                        DestroyEntity(true, entity, children, ref instanceIDs, ref entityManager);
                    }
                    else if (index < characterBodies.Length && !characterBodies[index].IsGrounded)
                    {
                        result |= EnabledFlags.Drop;

                        target.immunizedTime = 0.0f;
                        target.invincibleTime = 0.0f;

                        if (index < characterGravityFactors.Length)
                        {
                            ThirdPersionCharacterGravityFactor characterGravityFactor;
                            characterGravityFactor.value = 1.0f;
                            characterGravityFactors[index] = characterGravityFactor;
                        }

                        entityManager.AddComponent<FallToDestroy>(0, entityArray[index]);
                    }

                    if ((result & EnabledFlags.Die) != EnabledFlags.Die)
                    {
                        result |= EnabledFlags.Die;

                        if (target.times > 0 && targetInstance.recoveryChance > random.NextFloat())
                        {
                            result |= EnabledFlags.Recovery;

                            target.invincibleTime =
                                target.times-- > targetInstance.recoveryTimeBeenKeptOfMaxTimes &&
                                EffectShared.keepRecoveryTime
                                    ? targetInstance.recoveryTime
                                    : float.MaxValue;

                            target.hp = 0;

                            targetHP.value = targetInstance.hpMax;
                            targetHP.shield = 0;
                            //targetHP.layerMask = damageLayerMask;
                            targetHP.messageLayerMask = 1; //messageLayerMask;

                            if (!targetInstance.recoveryMessageName.IsEmpty && messages.IsCreated)
                            {
                                message.key = 0;
                                message.name = targetInstance.recoveryMessageName;
                                message.value = targetInstance.recoveryMessageValue;
                                messages.Add(message);

                                result |= EnabledFlags.Message;
                            }

                            if (isFallToDestroy)
                                entityManager.RemoveComponent<FallToDestroy>(0, entityArray[index]);
                        }
                        else //if (index >= delayDestroys.Length || delayDestroys[index].GetTime(time) > deltaTime)
                            DestroyEntity(false, entityArray[index], children, ref instanceIDs, ref entityManager);
                    }

                    if (!isFallToDestroy)
                    {
                        if (index < targetLevels.Length &&
                            this.levelStatus.IsValid)
                        {
                            var targetLevel = targetLevels[index];

                            ref var levelStatus = ref this.levelStatus.ValueRW;
                            Interlocked.Add(ref levelStatus.value, targetLevel.value);
                            Interlocked.Add(ref levelStatus.exp, targetLevel.exp);
                            Interlocked.Add(ref levelStatus.gold,
                                math.abs(targetLevel.goldMultiplier) > math.FLT_MIN_NORMAL
                                    ? ComputeDamage(targetLevel.gold, targetLevel.goldMultiplier, ref random)
                                    : targetLevel.gold);

                            Interlocked.Increment(ref levelStatus.killCount);

                            if (EffectTargetData.TargetType.Boss == targetInstance.targetType)
                                Interlocked.Increment(ref levelStatus.killBossCount);
                        }

                        if (index < instances.Length && index < prefabs.Length)
                        {
                            ref var definition = ref instances[index].definition.Value;
                            if (definition.prefabs.Length > 0)
                            {
                                Entity entity = entityArray[index];

                                if (!EffectDamageParent.TryGetComponent(
                                        entity,
                                        damageParentMap,
                                        damages,
                                        out EffectDamage instanceDamage,
                                        out _))
                                    instanceDamage.scale = 1.0f;

                                EffectDamageParent instanceDamageParent;
                                if (index < damageParents.Length)
                                    instanceDamageParent =
                                        damageParents[index].GetRoot(damageParentMap /*, damages*/);
                                else
                                {
                                    instanceDamageParent.index = -1;
                                    instanceDamageParent.entity = entity;
                                }

                                __Drop(
                                    damageLayerMask,
                                    cameraRotation,
                                    math.RigidTransform(localToWorlds[index].Value),
                                    entity,
                                    instanceDamage,
                                    instanceDamageParent,
                                    index < inputMessages.Length ? inputMessages[index] : default,
                                    prefabs[index],
                                    ref damageInstances,
                                    //ref entityManager,
                                    //ref prefabLoader,
                                    ref definition.buffs,
                                    ref definition.prefabs,
                                    ref random);
                            }
                        }
                    }
                }

                targetHPs[index] = targetHP;
            }
            else
                result |= EnabledFlags.Invincible;

            targetDamages[index] = default;

            targets[index] = target;

            if (isRemote && targetDamageRemotes.Length > 0)
                result |= EnabledFlags.KeepDamage;
            
            return result;
        }
    }

    [BurstCompile]
    private struct ApplyEx : IJobChunk
    {
        public float deltaTime;
        public double time;
        
        public quaternion cameraRotation;
        
        public Entity levelStatusEntity;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<LevelStatus> levelStates;
        
        [ReadOnly] 
        public ComponentLookup<EffectDamage> damages;

        [ReadOnly]
        public ComponentLookup<EffectDamageParent> damageParents;

        [ReadOnly] 
        public BufferLookup<Child> children;

        [ReadOnly] 
        public BufferTypeHandle<EffectPrefab> prefabType;

        [ReadOnly]
        public BufferTypeHandle<EffectMessage> inputMessageType;

        [ReadOnly]
        public BufferTypeHandle<EffectTargetMessage> targetMessageType;

        [ReadOnly]
        public EntityTypeHandle entityType;

        [ReadOnly]
        public ComponentTypeHandle<LocalToWorld> localToWorldType;

        [ReadOnly]
        public ComponentTypeHandle<CameraRotation> cameraRotationType;

        [ReadOnly]
        public ComponentTypeHandle<RemoteIdentity> remoteIdentityType;

        [ReadOnly]
        public ComponentTypeHandle<FallToDestroy> fallToDestroyType;

        [ReadOnly]
        public ComponentTypeHandle<EffectDamageParent> damageParentType;

        [ReadOnly]
        public ComponentTypeHandle<EffectDefinitionData> instanceType;

        [ReadOnly]
        public ComponentTypeHandle<EffectTargetData> targetInstanceType;

        [ReadOnly]
        public ComponentTypeHandle<EffectTargetLevel> targetLevelType;

        [ReadOnly] 
        public ComponentTypeHandle<EffectTargetDamageScale> targetDamageScaleType;

        [ReadOnly]
        public ComponentTypeHandle<EffectTargetImmunityDefinitionData> targetImmunityType;

        public ComponentTypeHandle<EffectTargetImmunityStatus> targetImmunityStatusType;

        public ComponentTypeHandle<EffectTargetDamage> targetDamageType;

        public ComponentTypeHandle<EffectTargetHP> targetHPType;

        public ComponentTypeHandle<EffectTarget> targetType;

        public ComponentTypeHandle<ThirdPersionCharacterGravityFactor> characterGravityFactorType;

        public ComponentTypeHandle<KinematicCharacterBody> characterBodyType;

        public ComponentTypeHandle<DelayDestroy> delayDestroyType;

        public BufferTypeHandle<DelayTime> delayTimeType;

        public BufferTypeHandle<Message> outputMessageType;

        public BufferTypeHandle<MessageParameter> messageParameterType;

        public BufferTypeHandle<RemoteEffectTargetDamage> targetDamageRemoteType;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs;

        public EntityCommandBuffer.ParallelWriter entityManager;
        
        public PrefabLoader.ParallelWriter prefabLoader;

        public NativeQueue<DamageInstance>.ParallelWriter damageInstances;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            ulong hash = math.asulong(time);

            Apply apply;
            apply.isRemote = chunk.Has(ref remoteIdentityType);
            apply.isFallToDestroy = chunk.Has(ref fallToDestroyType);
            apply.deltaTime = deltaTime;
            apply.time = time;
            apply.cameraRotation = cameraRotation;
            apply.random = Random.CreateFromIndex((uint)hash ^ (uint)(hash >> 32) ^ (uint)unfilteredChunkIndex);
            apply.levelStatus = levelStates.HasComponent(levelStatusEntity) ? levelStates.GetRefRW(levelStatusEntity) : default;
            apply.damages = damages;
            apply.damageParentMap = damageParents;
            apply.children = children;
            apply.prefabs = chunk.GetBufferAccessor(ref prefabType);
            apply.inputMessages = chunk.GetBufferAccessor(ref inputMessageType);
            apply.targetMessages = chunk.GetBufferAccessor(ref targetMessageType);
            apply.entityArray = chunk.GetNativeArray(entityType);
            apply.localToWorlds = chunk.GetNativeArray(ref localToWorldType);
            apply.characterBodies = chunk.GetNativeArray(ref characterBodyType);
            apply.cameraRotations = chunk.GetNativeArray(ref cameraRotationType);
            apply.instances = chunk.GetNativeArray(ref instanceType);
            apply.damageParents = chunk.GetNativeArray(ref damageParentType);
            apply.targetInstances = chunk.GetNativeArray(ref targetInstanceType);
            apply.targetLevels = chunk.GetNativeArray(ref targetLevelType);
            apply.targetDamageScales = chunk.GetNativeArray(ref targetDamageScaleType);
            apply.targetImmunities = chunk.GetNativeArray(ref targetImmunityType);
            apply.targetImmunityStates = chunk.GetNativeArray(ref targetImmunityStatusType);
            apply.targetDamages = chunk.GetNativeArray(ref targetDamageType);
            apply.targetHPs = chunk.GetNativeArray(ref targetHPType);
            apply.targets = chunk.GetNativeArray(ref targetType);
            apply.characterGravityFactors = chunk.GetNativeArray(ref characterGravityFactorType);
            apply.delayDestroys = chunk.GetNativeArray(ref delayDestroyType);
            apply.delayTimes = chunk.GetBufferAccessor(ref delayTimeType);
            apply.outputMessages = chunk.GetBufferAccessor(ref outputMessageType);
            apply.messageParameters = chunk.GetBufferAccessor(ref messageParameterType);
            apply.targetDamageRemotes = chunk.GetBufferAccessor(ref targetDamageRemoteType);
            apply.instanceIDs = instanceIDs;
            apply.entityManager = entityManager;
            apply.prefabLoader = prefabLoader;
            apply.damageInstances = damageInstances;

            bool isCharacter = chunk.Has(ref characterBodyType);
            EnabledFlags result;
            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                result = apply.Execute(i);
                
                if((result & EnabledFlags.Message) == EnabledFlags.Message)
                    chunk.SetComponentEnabled(ref outputMessageType, i, true);

                if ((result & EnabledFlags.Drop) == EnabledFlags.Drop)
                    chunk.SetComponentEnabled(ref targetType, i, false);
                else if ((result & EnabledFlags.Die) == EnabledFlags.Die)
                {
                    if(i < apply.delayDestroys.Length)
                        chunk.SetComponentEnabled(ref delayDestroyType, i, true);
                    
                    if(isCharacter)
                        chunk.SetComponentEnabled(ref characterBodyType, i, false);

                    if((result & EnabledFlags.Recovery) == EnabledFlags.Recovery)
                        chunk.SetComponentEnabled(ref targetHPType, i, true);
                    else
                        chunk.SetComponentEnabled(ref targetType, i, false);
                }
                else
                {
                    if(isCharacter && (result & EnabledFlags.Recovery) == EnabledFlags.Recovery)
                        chunk.SetComponentEnabled(ref characterBodyType, i, true);

                    chunk.SetComponentEnabled(ref targetHPType, i,
                        (result & EnabledFlags.Invincible) == EnabledFlags.Invincible);
                }

                chunk.SetComponentEnabled(ref targetDamageType, i, (result & EnabledFlags.KeepDamage) == EnabledFlags.KeepDamage);
            }
        }
    }

    [BurstCompile]
    private struct ComputeDamageStatistics : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] 
        public NativeArray<int> total;
        
        [ReadOnly] 
        public BufferTypeHandle<EffectDamageStatistic> statisticType;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask,
            in v128 chunkEnabledMask)
        {
            int totalCount = 0, totalValue = 0, totalValueClamp = 0;

            var statistics = chunk.GetBufferAccessor(ref statisticType);
            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                foreach (var statistic in statistics[i])
                {
                    totalCount += statistic.count;
                    totalValue += statistic.value;
                    totalValueClamp += statistic.valueClamp;
                }
            }

            var span = total.AsSpan();
            Interlocked.Add(ref span[0], totalCount);
            Interlocked.Add(ref span[1], totalValue);
            Interlocked.Add(ref span[2], totalValueClamp);
        }
    }

    [BurstCompile]
    private struct ComputeDamageDistributions : IJobChunk
    {
        [ReadOnly]
        public NativeArray<int> total;
        
        [ReadOnly] 
        public BufferTypeHandle<EffectDamageStatistic> statisticType;
        
        public ComponentTypeHandle<EffectDamageDistribution> distributionType;
        
        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            int totalCount = total[0], totalValue = total[1], totalValueClamp = total[2], count, value, valueClamp;
            EffectDamageDistribution distribution;
            var statistics = chunk.GetBufferAccessor(ref statisticType);
            var distributions = chunk.GetNativeArray(ref distributionType);
            var iterator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
            while (iterator.NextEntityIndex(out int i))
            {
                count = 0;
                value = 0;
                valueClamp = 0;
                foreach (var statistic in statistics[i])
                {
                    count += statistic.count;
                    value += statistic.value;
                    valueClamp += statistic.valueClamp;
                }
                
                distribution.countRatio =  totalCount > 0 ? count * 1.0f / totalCount : 0.5f;
                distribution.valueRatio =  totalValue > 0 ? value * 1.0f / totalValue : 0.5f;
                distribution.valueClampRatio =  totalValueClamp > 0 ? valueClamp * 1.0f / totalValueClamp : 0.5f;
                
                distributions[i] = distribution;
            }
        }
    }

    private int __frameCount;
    //private float __deltaTime;

    //private double __time;
    
    private ComponentLookup<PhysicsCollider> __physicsColliders;

    private ComponentLookup<KinematicCharacterProperties> __characterProperties;

    private ComponentLookup<CharacterInterpolation> __characterInterpolations;
    private ComponentLookup<PhysicsGraphicalInterpolationBuffer> __physicsGraphicalInterpolationBuffers;

    private ComponentLookup<LevelStatus> __levelStates;

    private ComponentLookup<EffectRage> __rages;

    private ComponentLookup<EffectDamage> __damages;

    private ComponentLookup<EffectDamageParent> __damageParents;

    private ComponentLookup<EffectTargetDamageScale> __targetDamageScales;

    private EntityTypeHandle __entityType;
    
    private ComponentTypeHandle<Parent> __parentType;

    private ComponentTypeHandle<LocalToWorld> __localToWorldType;

    private ComponentTypeHandle<CameraRotation> __cameraRotationType;

    private ComponentTypeHandle<RemoteIdentity> __remoteIdentityType;

    private ComponentTypeHandle<FallToDestroy> __fallToDestroyType;

    private ComponentTypeHandle<EffectDamageParent> __damageParentType;

    private ComponentTypeHandle<EffectDefinitionData> __instanceType;

    private ComponentTypeHandle<EffectTargetData> __targetInstanceType;

    private ComponentTypeHandle<DelayDestroy> __delayDestroyType;

    private ComponentTypeHandle<SimulationCollision> __simulationCollisionType;

    private BufferTypeHandle<SimulationEvent> __simulationEventType;

    private BufferTypeHandle<DelayTime> __delayTimeType;

    private BufferTypeHandle<RemoteEffectTargetDamage> __targetDamageRemoteType;

    private BufferTypeHandle<MessageParameter> __messageParameterType;

    private BufferTypeHandle<Message> __outputMessageType;

    private BufferTypeHandle<EffectMessage> __inputMessageType;

    private BufferTypeHandle<EffectTargetMessage> __targetMessageType;
    
    private BufferTypeHandle<EffectPrefab> __prefabType;

    private BufferTypeHandle<EffectStatusTarget> __statusTargetType;

    private BufferTypeHandle<EffectDamageStatistic> __damageStatisticType;
        
    private ComponentTypeHandle<EffectDamageDistribution> __damageDistributionType;

    private ComponentTypeHandle<EffectStatus> __statusType;

    private ComponentTypeHandle<EffectTargetLevel> __targetLevelType;

    private ComponentTypeHandle<EffectTargetImmunityDefinitionData> __targetImmunityType;

    private ComponentTypeHandle<EffectTargetImmunityStatus> __targetImmunityStatusType;

    private ComponentTypeHandle<EffectTargetDamageScale> __targetDamageScaleType;

    private ComponentTypeHandle<EffectTargetDamage> __targetDamageType;
    private ComponentTypeHandle<EffectTargetHP> __targetHPType;
    
    private ComponentTypeHandle<EffectTarget> __targetType;

    private ComponentTypeHandle<KinematicCharacterBody> __characterBodyType;

    private ComponentTypeHandle<ThirdPersionCharacterGravityFactor> __characterGravityFactorType;

    private ComponentLookup<KinematicCharacterBody> __characterBodies;
    private ComponentLookup<MiniSpringboardLaunchState> __springboardLaunchStates;
    private ComponentLookup<MiniSpringboardSource> __springboardSources;

    private ComponentLookup<EffectStatus> __states;
    
    private ComponentLookup<EffectTarget> __targets;
    private ComponentLookup<EffectTargetBuff> __targetBuffs;
    
    private ComponentLookup<EffectTargetDamage> __targetDamages;
    private ComponentLookup<EffectTargetHP> __targetHPs;

    private ComponentLookup<EffectTargetLevel> __targetLevels;

    private ComponentLookup<DelayDestroy> __delayDestroies;
    
    private ComponentLookup<DropToDamage> __dropToDamages;

    private ComponentLookup<CameraRotation> __cameraRotations;

    private ComponentLookup<LocalToWorld> __localToWorlds;

    private ComponentLookup<CopyMatrixToTransformInstanceID> __instanceIDs;
    
    private BufferLookupBuffer<Message> __outputMessages;
    
    private BufferLookup<MessageParameter> __messageParameters; 

    private BufferLookup<EffectDamageStatistic> __damageStatistics;

    private BufferLookup<EffectStatusTarget> __statusTargets;
    private BufferLookup<Child> __children;

    private EntityQuery __groupToSpawn;

    private EntityQuery __groupToDestroy;

    private EntityQuery __groupToClear;

    private EntityQuery __groupToCollect;

    private EntityQuery __groupToApply;
    
    private EntityQuery __groupToDamages;

    private PrefabLoader __prefabLoader;
    
    private NativeQueue<DamageInstance> __damageInstances;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        __physicsColliders = state.GetComponentLookup<PhysicsCollider>(true);
        __characterProperties = state.GetComponentLookup<KinematicCharacterProperties>(true);
        __characterInterpolations =  state.GetComponentLookup<CharacterInterpolation>();
        __physicsGraphicalInterpolationBuffers =  state.GetComponentLookup<PhysicsGraphicalInterpolationBuffer>();
        __levelStates = state.GetComponentLookup<LevelStatus>();
        __targets = state.GetComponentLookup<EffectTarget>(true);
        __rages = state.GetComponentLookup<EffectRage>(true);
        __damages = state.GetComponentLookup<EffectDamage>();
        __damageParents = state.GetComponentLookup<EffectDamageParent>(true);
        __targetDamageScales = state.GetComponentLookup<EffectTargetDamageScale>(true);
        __entityType = state.GetEntityTypeHandle();
        __parentType = state.GetComponentTypeHandle<Parent>(true);
        __localToWorldType = state.GetComponentTypeHandle<LocalToWorld>(true);
        __cameraRotationType = state.GetComponentTypeHandle<CameraRotation>(true);
        __remoteIdentityType = state.GetComponentTypeHandle<RemoteIdentity>(true);
        __fallToDestroyType = state.GetComponentTypeHandle<FallToDestroy>(true);
        __damageParentType = state.GetComponentTypeHandle<EffectDamageParent>(true);
        __instanceType = state.GetComponentTypeHandle<EffectDefinitionData>(true);
        __targetInstanceType = state.GetComponentTypeHandle<EffectTargetData>(true);
        __delayDestroyType = state.GetComponentTypeHandle<DelayDestroy>();
        __simulationCollisionType = state.GetComponentTypeHandle<SimulationCollision>(true);
        __simulationEventType = state.GetBufferTypeHandle<SimulationEvent>();
        __delayTimeType = state.GetBufferTypeHandle<DelayTime>();
        __targetDamageRemoteType = state.GetBufferTypeHandle<RemoteEffectTargetDamage>();
        __messageParameterType = state.GetBufferTypeHandle<MessageParameter>();
        __outputMessageType = state.GetBufferTypeHandle<Message>();
        __inputMessageType = state.GetBufferTypeHandle<EffectMessage>(true);
        __targetMessageType = state.GetBufferTypeHandle<EffectTargetMessage>(true);
        __prefabType = state.GetBufferTypeHandle<EffectPrefab>(true);
        __statusTargetType = state.GetBufferTypeHandle<EffectStatusTarget>();
        __damageStatisticType = state.GetBufferTypeHandle<EffectDamageStatistic>(true);
        __damageDistributionType = state.GetComponentTypeHandle<EffectDamageDistribution>();
        __statusType = state.GetComponentTypeHandle<EffectStatus>();
        __targetLevelType = state.GetComponentTypeHandle<EffectTargetLevel>(true);
        __targetImmunityType = state.GetComponentTypeHandle<EffectTargetImmunityDefinitionData>(true);
        __targetImmunityStatusType = state.GetComponentTypeHandle<EffectTargetImmunityStatus>();
        __targetDamageScaleType = state.GetComponentTypeHandle<EffectTargetDamageScale>();
        __targetDamageType = state.GetComponentTypeHandle<EffectTargetDamage>();
        __targetHPType = state.GetComponentTypeHandle<EffectTargetHP>();
        __targetType = state.GetComponentTypeHandle<EffectTarget>();
        __characterBodyType = state.GetComponentTypeHandle<KinematicCharacterBody>();
        __characterGravityFactorType = state.GetComponentTypeHandle<ThirdPersionCharacterGravityFactor>();
        __characterBodies = state.GetComponentLookup<KinematicCharacterBody>();
        __springboardLaunchStates = state.GetComponentLookup<MiniSpringboardLaunchState>();
        __springboardSources = state.GetComponentLookup<MiniSpringboardSource>(true);
        __states = state.GetComponentLookup<EffectStatus>();
        __targetBuffs = state.GetComponentLookup<EffectTargetBuff>();
        __targetDamages = state.GetComponentLookup<EffectTargetDamage>();
        __targetHPs = state.GetComponentLookup<EffectTargetHP>();
        __targetLevels = state.GetComponentLookup<EffectTargetLevel>();
        __delayDestroies = state.GetComponentLookup<DelayDestroy>();
        __dropToDamages = state.GetComponentLookup<DropToDamage>();
        __cameraRotations = state.GetComponentLookup<CameraRotation>(true);
        __localToWorlds = state.GetComponentLookup<LocalToWorld>();
        __instanceIDs = state.GetComponentLookup<CopyMatrixToTransformInstanceID>();
        __messageParameters = state.GetBufferLookup<MessageParameter>();
        __damageStatistics = state.GetBufferLookup<EffectDamageStatistic>();
        __statusTargets = state.GetBufferLookup<EffectStatusTarget>();
        __children = state.GetBufferLookup<Child>(true);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToSpawn = builder
                .WithAll<EffectTargetBuff>()
                .Build(ref state);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToDestroy = builder
                .WithAll<FallToDestroy>()
                .WithNone<EffectTarget>()
                .WithPresentRW<EffectTargetDamage>()
                .Build(ref state);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToClear = builder
                .WithAllRW<EffectStatusTarget>()
                .WithPresent<SimulationEvent>()
                .Build(ref state);

        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToCollect = builder
                .WithAll<EffectDefinitionData>()
                .WithAllRW<EffectStatus>()
                .WithPresentRW<EffectStatusTarget>()
                .WithAny<EffectPrefab, SimulationEvent>()
                .Build(ref state);
        
        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToApply = builder
                .WithAllRW<EffectTarget>()
                .WithAny<EffectTargetDamage, EffectTargetHP>()
                .Build(ref state);
        
        using (var builder = new EntityQueryBuilder(Allocator.Temp))
            __groupToDamages = builder
                .WithAll<EffectDamageStatistic>()
                .WithAllRW<EffectDamageDistribution>()
                .Build(ref state);

        state.RequireForUpdate<BeginInitializationEntityCommandBufferSystem.Singleton>();

        state.RequireForUpdate<FixedFrame>();

        __prefabLoader = new PrefabLoader(ref state);

        __outputMessages = new BufferLookupBuffer<Message>(ref state, Allocator.Persistent);

        __damageInstances = new NativeQueue<DamageInstance>(Allocator.Persistent);
    }

    [BurstCompile]
    public void OnDestroy(ref SystemState state)
    {
        __outputMessages.Dispose();
        __damageInstances.Dispose();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        __entityType.Update(ref state);
        __children.Update(ref state);
        __damages.Update(ref state);
        __damageParents.Update(ref state);
        __prefabType.Update(ref state);
        __inputMessageType.Update(ref state);
        __damageParentType.Update(ref state);
        __instanceType.Update(ref state);
        __targetDamageType.Update(ref state);
        __targetType.Update(ref state);
        __characterBodyType.Update(ref state);
        __instanceIDs.Update(ref state);

        var results = __outputMessages.results;
        
        results.Update(ref state);

        double time = SystemAPI.Time.ElapsedTime;

        var jobHandle = state.Dependency;

        var damageInstances = __damageInstances.AsParallelWriter();
        var prefabLoader = __prefabLoader.AsParallelWriter();

        var entityCommandBuffer = SystemAPI.GetSingleton<BeginInitializationEntityCommandBufferSystem.Singleton>()
            .CreateCommandBuffer(state.WorldUnmanaged);

        var entityManager = entityCommandBuffer.AsParallelWriter();

        quaternion cameraRotation = SystemAPI.TryGetSingleton<MainCameraTransform>(out var mainCameraTransform)
            ? mainCameraTransform.rotation
            : quaternion.identity;

        var fixedFrame = SystemAPI.GetSingleton<FixedFrame>();
        bool isFixedFrame = fixedFrame.count > __frameCount;
        if (isFixedFrame)
        {
            __frameCount = fixedFrame.count;

            __messageParameters.Update(ref state);
            __characterInterpolations.Update(ref state);
            __physicsGraphicalInterpolationBuffers.Update(ref state);
            __statusTargets.Update(ref state);
            __states.Update(ref state);
            __targetBuffs.Update(ref state);

            Instantiate instantiate;
            instantiate.time = time;
            instantiate.instanceIDs = __instanceIDs;
            //instantiate.damageParents = __damageParents;
            instantiate.children = __children;
            instantiate.messages = results;
            instantiate.messageParameters = __messageParameters;
            instantiate.statusTargets = __statusTargets;
            instantiate.states = __states;
            instantiate.damages = __damages;
            instantiate.targetBuffs = __targetBuffs;
            instantiate.characterInterpolations = __characterInterpolations;
            instantiate.physicsGraphicalInterpolationBuffers = __physicsGraphicalInterpolationBuffers;
            instantiate.damageInstances = __damageInstances;
            instantiate.entityManager = entityCommandBuffer;
            instantiate.prefabLoader = __prefabLoader.AsWriter();
            jobHandle = instantiate.ScheduleByRef(jobHandle);

            __targets.Update(ref state);
            __parentType.Update(ref state);
            __simulationEventType.Update(ref state);

            SpawnEx spawn;
            spawn.targets = __targets;
            spawn.children = __children;
            spawn.entityType = __entityType;
            spawn.parentType = __parentType;
            spawn.simulationEventType = __simulationEventType;
            spawn.instanceIDs = __instanceIDs;
            spawn.entityManager = entityManager;
            jobHandle = spawn.ScheduleParallelByRef(__groupToSpawn, jobHandle);

            DestroyEx destroy;
            destroy.characterBodyType = __characterBodyType;
            destroy.targetType = __targetType;
            destroy.targetDamageType = __targetDamageType;
            jobHandle = destroy.ScheduleParallelByRef(__groupToDestroy, jobHandle);

            __statusTargetType.Update(ref state);
            __statusType.Update(ref state);

            ClearEx clear;
            //clear.deltaTime = deltaTime;
            clear.time = time;
            clear.instanceType = __instanceType;
            clear.simulationEventType = __simulationEventType;
            clear.statusTargetType = __statusTargetType;
            clear.statusType = __statusType;
            //var jobHandle = JobHandle.CombineDependencies(instantiateJobHandle, spawnJobHandle);
            jobHandle = clear.ScheduleParallelByRef(__groupToClear, jobHandle);

            __physicsColliders.Update(ref state);
            __characterProperties.Update(ref state);
            __cameraRotations.Update(ref state);
            __rages.Update(ref state);
            __targetDamageScales.Update(ref state);
            __simulationCollisionType.Update(ref state);
            __targetDamages.Update(ref state);
            __targetHPs.Update(ref state);
            __targetLevels.Update(ref state);
            __delayDestroies.Update(ref state);
            __dropToDamages.Update(ref state);
            __characterBodies.Update(ref state);
            __springboardLaunchStates.Update(ref state);
            __springboardSources.Update(ref state);
            __localToWorlds.Update(ref state);
            __damageStatistics.Update(ref state);

            CollectEx collect;
            //collect.deltaTime = deltaTime;
            collect.time = time;
            collect.cameraRotation = cameraRotation;
            collect.messages = results;
            collect.children = __children;
            collect.physicsColliders = __physicsColliders;
            collect.characterProperties = __characterProperties;
            collect.cameraRotations = __cameraRotations;
            collect.targets = __targets;
            collect.targetDamageScales = __targetDamageScales;
            collect.damageParents = __damageParents;
            collect.damages = __damages;
            collect.rages = __rages;
            collect.entityType = __entityType;
            collect.damageParentType = __damageParentType;
            collect.instanceType = __instanceType;
            collect.simulationCollisionType = __simulationCollisionType;
            collect.simulationEventType = __simulationEventType;
            collect.prefabType = __prefabType;
            collect.inputMessageType = __inputMessageType;
            collect.statusTargetType = __statusTargetType;
            collect.statusType = __statusType;
            collect.targetDamages = __targetDamages;
            collect.targetHPs = __targetHPs;
            collect.targetLevels = __targetLevels;
            collect.delayDestroies = __delayDestroies;
            collect.dropToDamages = __dropToDamages;
            collect.characterBodies = __characterBodies;
            collect.springboardLaunchStates = __springboardLaunchStates;
            collect.springboardSources = __springboardSources;
            collect.localToWorlds = __localToWorlds;
            collect.instanceIDs = __instanceIDs;
            collect.damageStatistics = __damageStatistics;
            collect.outputMessages = __outputMessages.AsParallelWriter();
            collect.entityManager = entityManager;
            //collect.prefabLoader = prefabLoader;
            collect.damageInstances = damageInstances;
            //jobHandle = JobHandle.CombineDependencies(jobHandle, destroyJobHandle);
            jobHandle = collect.ScheduleParallelByRef(__groupToCollect, jobHandle);
        }

        __levelStates.Update(ref state);
        __localToWorldType.Update(ref state);
        __cameraRotationType.Update(ref state);
        __remoteIdentityType.Update(ref state);
        __fallToDestroyType.Update(ref state);
        __characterGravityFactorType.Update(ref state);
        __delayDestroyType.Update(ref state);
        __targetInstanceType.Update(ref state);
        __targetLevelType.Update(ref state);
        __targetImmunityType.Update(ref state);
        __targetImmunityStatusType.Update(ref state);
        __targetMessageType.Update(ref state);
        __targetDamageScaleType.Update(ref state);
        __targetHPType.Update(ref state);
        __outputMessageType.Update(ref state);
        __messageParameterType.Update(ref state);
        __targetDamageRemoteType.Update(ref state);
        __delayTimeType.Update(ref state);

        /*if (deltaTime > math.FLT_MIN_NORMAL)
            __time += deltaTime;
        else if(__frameCount > 0)
            __time += __time / __frameCount;

        ++__frameCount;*/

        //deltaTime = fixedFrame.deltaTime * (fixedFrame.count - __frameCount);

        ApplyEx apply;
        SystemAPI.TryGetSingletonEntity<LevelStatus>(out apply.levelStatusEntity);

        apply.deltaTime = LevelShared.unscaledDeltaTime;
        apply.time = time;
        apply.cameraRotation = cameraRotation;
        apply.levelStates = __levelStates;
        apply.children = __children;
        apply.damages = __damages;
        apply.damageParents = __damageParents;
        apply.prefabType = __prefabType;
        apply.inputMessageType = __inputMessageType;
        apply.targetMessageType = __targetMessageType;
        apply.entityType = __entityType;
        apply.localToWorldType = __localToWorldType;
        apply.cameraRotationType = __cameraRotationType;
        apply.remoteIdentityType = __remoteIdentityType;
        apply.fallToDestroyType = __fallToDestroyType;
        apply.damageParentType = __damageParentType;
        apply.instanceType = __instanceType;
        apply.targetInstanceType = __targetInstanceType;
        apply.targetLevelType = __targetLevelType;
        apply.targetDamageScaleType = __targetDamageScaleType;
        apply.targetDamageType = __targetDamageType;
        apply.targetHPType = __targetHPType;
        apply.targetImmunityType = __targetImmunityType;
        apply.targetImmunityStatusType = __targetImmunityStatusType;
        apply.targetType = __targetType;
        apply.characterBodyType = __characterBodyType;
        apply.characterGravityFactorType = __characterGravityFactorType;
        apply.delayDestroyType = __delayDestroyType;
        apply.delayTimeType = __delayTimeType;
        apply.outputMessageType = __outputMessageType;
        apply.messageParameterType = __messageParameterType;
        apply.targetDamageRemoteType = __targetDamageRemoteType;
        apply.instanceIDs = __instanceIDs;
        apply.entityManager = entityManager;
        apply.prefabLoader = prefabLoader;
        apply.damageInstances = damageInstances;
        var applyJobHandle = apply.ScheduleParallelByRef(__groupToApply,
            isFixedFrame ? __outputMessages.Schedule(ref state, jobHandle) : jobHandle);

        __damageStatisticType.Update(ref state);
        var totalDamages = CollectionHelper.CreateNativeArray<int>(3, state.WorldUpdateAllocator);
        ComputeDamageStatistics computeDamageStatistics;
        computeDamageStatistics.total = totalDamages;
        computeDamageStatistics.statisticType = __damageStatisticType;
        var computeDamagesJobHandle = computeDamageStatistics.ScheduleParallelByRef(__groupToDamages, jobHandle);

        __damageDistributionType.Update(ref state);
        ComputeDamageDistributions computeDamageDistributions;
        computeDamageDistributions.total = totalDamages;
        computeDamageDistributions.statisticType = __damageStatisticType;
        computeDamageDistributions.distributionType = __damageDistributionType;
        computeDamagesJobHandle =
            computeDamageDistributions.ScheduleParallelByRef(__groupToDamages, computeDamagesJobHandle);

        state.Dependency = JobHandle.CombineDependencies(applyJobHandle, computeDamagesJobHandle);
    }

    public static int ComputeDamage(int value, float scale, ref Random random)
    {
        float result = value * scale;

        float min = math.floor(result);
        return (int)math.select(
            min, 
            math.ceil(result), 
            result - min > random.NextFloat());
    }

    public static void DestroyEntity(
        bool isRoot, 
        in Entity entity, 
        in BufferLookup<Child> children, 
        ref ComponentLookup<CopyMatrixToTransformInstanceID> instanceIDs, 
        ref EntityCommandBuffer.ParallelWriter entityManager, 
        int sortKey = int.MaxValue - 1)
    {
        if (children.TryGetBuffer(entity, out var buffer))
        {
            int childSortKey = sortKey - 1;
            foreach (var child in buffer)
                DestroyEntity(false, child.Value, children, ref instanceIDs, ref entityManager, childSortKey);
        }

        if (!isRoot)
        {
            if (instanceIDs.TryGetComponent(entity, out var instanceID))
            {
                instanceID.isSendMessageOnDestroy = true;
                
                instanceIDs[entity] = instanceID;
            }
            
            entityManager.DestroyEntity(sortKey, entity);
        }
    }

    private static void __Drop(
        int damageLayerMask, 
        in quaternion cameraRotation, 
        in RigidTransform transform,
        in Entity parent,
        in EffectDamage instanceDamage,
        in EffectDamageParent instanceDamageParent,
        in DynamicBuffer<EffectMessage> messages, 
        in DynamicBuffer<EffectPrefab> prefabs,
        ref NativeQueue<DamageInstance>.ParallelWriter damageInstances,
        //ref EntityCommandBuffer.ParallelWriter entityManager,
        //ref PrefabLoader.ParallelWriter prefabLoader,
        ref BlobArray<EffectDefinition.Buff> buffsDefinition,
        ref BlobArray<EffectDefinition.Prefab> prefabsDefinition,
        ref Random random)
    {
        int numPrefabs = prefabsDefinition.Length;
        if (numPrefabs < 1)
            return;

        //Parent instanceParent;
        //instanceParent.Value = parent;

        DamageInstance damageInstance;
        damageInstance.index = instanceDamageParent.index;
        damageInstance.root = instanceDamageParent.entity;
        damageInstance.layerMaskAndTags = instanceDamage.layerMaskAndTags;

        int i, j, numMessages;
        var randomSelector = new RandomSelector(ref random);
        for (i = 0; i < numPrefabs; ++i)
        {
            ref var prefab = ref prefabsDefinition[i];
            if (prefab.damageLayerMask != 0 && (prefab.damageLayerMask & damageLayerMask) == 0)
                continue;

            if (!prefab.layerMaskAndTags.BelongsTo(instanceDamage.layerMaskAndTags))
                continue;

            if (!randomSelector.Select(ref random, prefab.chance))
                continue;

            damageInstance.scale = instanceDamage.scale *
                                   (math.abs(prefab.damageScale) > math.FLT_MIN_NORMAL ? prefab.damageScale : 1.0f);

            if (prefab.buffIndex >= 0 && prefab.buffIndex < buffsDefinition.Length)
            {
                ref var buff = ref buffsDefinition[prefab.buffIndex];

                damageInstance.buffName = buff.name;
                damageInstance.buffCapacity = buff.capacity;
                damageInstance.buffInterval = buff.interval;
                damageInstance.buffScalePerCount = buff.damageScalePerCount * damageInstance.scale;
                damageInstance.scale *= buff.damageScale > math.FLT_MIN_NORMAL ? buff.damageScale : 1.0f;
            }
            else
            {
                damageInstance.buffName = default;
                damageInstance.buffCapacity = 0;
                damageInstance.buffInterval = 0.0f;
                damageInstance.buffScalePerCount = 0;
            }

            damageInstance.messages = default;
            numMessages = prefab.messageIndices.Length;
            for (j = 0; j < numMessages; ++j)
                damageInstance.messages.Add(messages[prefab.messageIndices[j]]);
            
            damageInstance.entityPrefabReference = prefabs[prefab.index].entityPrefabReference;
            switch (prefab.space)
            {
                case EffectSpace.Local:
                    damageInstance.parent = parent;
                    damageInstance.transform = RigidTransform.identity;

                    break;
                case EffectSpace.Camera:
                    damageInstance.parent = Entity.Null;
                    damageInstance.transform.rot = cameraRotation;
                    damageInstance.transform.pos = transform.pos;
                    break;
                default:
                    damageInstance.parent = Entity.Null;
                    damageInstance.transform = transform;

                    break;
            }

            if (prefab.randomAngleMin < prefab.randomAngleMax)
            {
                quaternion rotation = quaternion.AxisAngle(math.up(),
                    random.NextFloat(prefab.randomAngleMin, prefab.randomAngleMax));
                damageInstance.transform.rot = math.mul(damageInstance.transform.rot, rotation);
            }

            damageInstances.Enqueue(damageInstance);
        }

    }
}
