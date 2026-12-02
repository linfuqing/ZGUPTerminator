using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

public struct LevelSkillDefinition
{
    private struct NormalUpgradeCandidate
    {
        public LevelSkill card;
        public int groupIndex;
    }

    private struct SkillWeight
    {
        public int activeIndex;
        public float value;
        public float damageScale;
    }

    private struct GroupSkillWeight : IComparable<GroupSkillWeight>
    {
        public int groupIndex;
        public SkillWeight value;

        public int CompareTo(GroupSkillWeight other)
        {
            return other.value.value.CompareTo(value.value);
        }

    }

    public struct Priority
    {
        public int maxResultCount;
    }

    public struct Group
    {
        public bool isBackpack;
        public float weight;
        //public FixedString32Bytes name;
        public BlobArray<int> firstSkillIndices;
    }

    public struct SkillGroup
    {
        public int index;

        public float weight;
    }

    public struct Skill
    {
        public bool isInactive;
        public int priority;
        public int groupIndex;

        public BlobArray<int> skillGroupIndices;
        public BlobArray<int> nextSkillIndices;
    }

    public int maxActiveCount;

    public BlobArray<Priority> priorities;
    public BlobArray<Group> groups;
    public BlobArray<Skill> skills;
    public BlobArray<SkillGroup> skillGroups;

    internal bool SelectUpgrade(
        in NativeArray<SkillActiveIndex> activeIndices,
        in NativeArray<LevelSkillGroup> allowedGroups,
        in NativeArray<LevelSkillOpcode> opcodes,
        in NativeArray<LevelSkillMask> masks,
        bool isGoldEgg,
        ref DynamicBuffer<LevelSkill> results,
        ref Random random,
        out int styleIndex,
        in NativeArray<LevelGoldEggSkillPriority> goldEggPriorities = default)
    {
        using var normalCards = new NativeList<NormalUpgradeCandidate>(Allocator.Temp);
        using var branchCards = new NativeList<LevelSkill>(Allocator.Temp);
        using var branchRanges = new NativeList<int2>(Allocator.Temp);
        using var occupiedGroups = new NativeHashSet<int>(math.max(1, groups.Length), Allocator.Temp);
        using var normalSkillIndices = new NativeHashSet<int>(math.max(1, skills.Length), Allocator.Temp);
        bool hasMasks = masks.IsCreated;
        using var activatedGroups = new NativeHashSet<int>(math.max(1, groups.Length), Allocator.Temp);
        int weaponCount = __CollectActivatedGroups(activeIndices, activatedGroups);

        for (int slot = 0; slot < activeIndices.Length; ++slot)
        {
            int originIndex = activeIndices[slot].value;
            if ((uint)originIndex >= (uint)skills.Length)
                continue;

            ref var skill = ref skills[originIndex];
            int groupIndex = skill.groupIndex;
            if ((uint)groupIndex >= (uint)groups.Length || !occupiedGroups.Add(groupIndex) ||
                !__IsInGroup(groupIndex, allowedGroups, out float damageScale))
                continue;

            if (skill.isInactive && (isGoldEgg || !__CanActivateGroup(groupIndex, activatedGroups, weaponCount)))
                continue;

            bool isBranch = skill.priority > 0;
            int branchStart = branchCards.Length;
            for (int i = 0; i < skill.nextSkillIndices.Length; ++i)
            {
                int index = skill.nextSkillIndices[i];
                if ((uint)index >= (uint)skills.Length || (hasMasks && LevelSkillMask.Contains(index, masks)))
                    continue;

                var card = new LevelSkill
                {
                    activeIndex = slot,
                    originIndex = originIndex,
                    index = index,
                    damageScale = LevelSkillOpcode.Apply(opcodes, index, damageScale)
                };

                if (isBranch)
                {
                    if (branchCards.Length > branchStart && branchCards[branchStart].index == index)
                        continue;

                    branchCards.Add(card);
                    if (branchCards.Length - branchStart == 2)
                        break;
                }
                else if (normalSkillIndices.Add(index))
                    normalCards.Add(new NormalUpgradeCandidate { card = card, groupIndex = groupIndex });
            }

            if (branchCards.Length > branchStart)
                branchRanges.Add(new int2(branchStart, branchCards.Length));

        }

        if (!isGoldEgg && occupiedGroups.Count < maxActiveCount)
        {
            for (int groupIndex = 0; groupIndex < groups.Length; ++groupIndex)
            {
                if (occupiedGroups.Contains(groupIndex) ||
                    !__CanActivateGroup(groupIndex, activatedGroups, weaponCount) ||
                    !__IsInGroup(groupIndex, allowedGroups, out float damageScale))
                    continue;

                ref var firstSkills = ref groups[groupIndex].firstSkillIndices;
                for (int i = 0; i < firstSkills.Length; ++i)
                {
                    int index = firstSkills[i];
                    if ((hasMasks && LevelSkillMask.Contains(index, masks)) || !normalSkillIndices.Add(index))
                        continue;

                    normalCards.Add(new NormalUpgradeCandidate
                    {
                        groupIndex = groupIndex,
                        card = new LevelSkill
                        {
                            activeIndex = -1,
                            originIndex = -1,
                            index = index,
                            damageScale = LevelSkillOpcode.Apply(opcodes, index, damageScale)
                        }
                    });
                }
            }
        }

        if (isGoldEgg && goldEggPriorities.IsCreated && goldEggPriorities.Length > 0)
        {
            using var priorityStorage = new NativeArray<int>(groups.Length, Allocator.Temp);
            var groupPriorities = priorityStorage;
            foreach (var entry in goldEggPriorities)
                groupPriorities[entry.groupIndex] = math.max(groupPriorities[entry.groupIndex], entry.priority);

            int highestPriority = 0;
            foreach (var candidate in normalCards)
                highestPriority = math.max(highestPriority, groupPriorities[candidate.groupIndex]);

            foreach (var range in branchRanges)
            {
                int groupIndex = skills[branchCards[range.x].originIndex].groupIndex;
                highestPriority = math.max(highestPriority, groupPriorities[groupIndex]);
            }

            for (int i = normalCards.Length - 1; i >= 0; --i)
                if (groupPriorities[normalCards[i].groupIndex] < highestPriority)
                    normalCards.RemoveAtSwapBack(i);

            for (int i = branchRanges.Length - 1; i >= 0; --i)
            {
                int groupIndex = skills[branchCards[branchRanges[i].x].originIndex].groupIndex;
                if (groupPriorities[groupIndex] < highestPriority)
                    branchRanges.RemoveAtSwapBack(i);
            }
        }

        int normalCount = normalCards.Length;
        int branchCount = branchRanges.Length;
        styleIndex = 0;
        if (normalCount == 0 && branchCount == 0)
            return false;

        // A is weighted by the number of cards beyond the three-card minimum.
        int normalWeight = math.max(0, normalCount - 2);
        if (branchCount > 0 && (normalWeight == 0 || random.NextInt(normalWeight + branchCount) >= normalWeight))
        {
            styleIndex = 1;
            int2 range = branchRanges[random.NextInt(branchCount)];
            for (int i = range.x; i < range.y; ++i)
                results.Add(branchCards[i]);
        }
        else
        {
            int count = isGoldEgg ? 1 : math.min(normalCount, 3);
            __SelectWeightedNormalUpgrades(
                activeIndices, normalCards, count, !isGoldEgg, ref results, ref random);
        }

        return true;
    }

    private void __SelectWeightedNormalUpgrades(
        in NativeArray<SkillActiveIndex> activeIndices,
        NativeList<NormalUpgradeCandidate> candidates,
        int count,
        bool prioritizeHighestWeight,
        ref DynamicBuffer<LevelSkill> results,
        ref Random random)
    {
        using var weightStorage = new NativeArray<double>(groups.Length, Allocator.Temp);
        using var countStorage = new NativeArray<int>(groups.Length, Allocator.Temp);
        var groupWeights = weightStorage;
        var groupCounts = countStorage;
        foreach (var active in activeIndices)
        {
            if ((uint)active.value >= (uint)skills.Length)
                continue;

            ref var skill = ref skills[active.value];
            if (skill.priority > 0)
                continue;

            for (int i = 0; i < skill.skillGroupIndices.Length; ++i)
            {
                ref var contribution = ref skillGroups[skill.skillGroupIndices[i]];
                groupWeights[contribution.index] += contribution.weight;
            }
        }

        foreach (var candidate in candidates)
            ++groupCounts[candidate.groupIndex];

        for (int groupIndex = 0; groupIndex < groups.Length; ++groupIndex)
        {
            // Use the configured base weight when active skills supply no positive weight.
            double weight = groupWeights[groupIndex];
            if (!(weight > math.FLT_MIN_NORMAL) || !math.isfinite(weight))
                weight = groups[groupIndex].weight;

            groupWeights[groupIndex] = weight > math.FLT_MIN_NORMAL && math.isfinite(weight) ? weight : 0.0;
        }

        for (int i = 0; i < count; ++i)
        {
            double totalWeight = 0.0;
            double highestWeight = 0.0;
            int highestWeightGroupCount = 0;
            for (int groupIndex = 0; groupIndex < groups.Length; ++groupIndex)
            {
                if (groupCounts[groupIndex] == 0)
                    continue;

                double weight = groupWeights[groupIndex];
                totalWeight += weight;
                if (weight > highestWeight)
                {
                    highestWeight = weight;
                    highestWeightGroupCount = 1;
                }
                else if (weight == highestWeight)
                    ++highestWeightGroupCount;
            }

            // Normal card offers fill slots by descending group weight. Gold eggs still roll among all weighted groups.
            if (prioritizeHighestWeight)
                totalWeight = highestWeight * highestWeightGroupCount;

            int selectedIndex = -1;
            if (totalWeight > 0.0)
            {
                double remaining = random.NextDouble() * totalWeight;
                for (int j = 0; j < candidates.Length; ++j)
                {
                    int groupIndex = candidates[j].groupIndex;
                    double weight = groupWeights[groupIndex];
                    if (weight == 0.0 || (prioritizeHighestWeight && weight < highestWeight))
                        continue;

                    // Share the group's weight across its remaining cards.
                    remaining -= weight / groupCounts[groupIndex];
                    selectedIndex = j;
                    if (remaining < 0.0)
                        break;
                }
            }

            // Fill any remaining choices from eligible cards when all remaining weights are zero.
            if (selectedIndex == -1)
                selectedIndex = random.NextInt(candidates.Length);

            var selected = candidates[selectedIndex];
            results.Add(selected.card);
            --groupCounts[selected.groupIndex];
            candidates.RemoveAtSwapBack(selectedIndex);
        }
    }

    public void Select(
        in NativeArray<SkillActiveIndex> activeIndices, 
        in NativeArray<LevelSkillGroup> groups, 
        in NativeArray<LevelSkillOpcode> opcodes,
        ref DynamicBuffer<LevelSkill> results, 
        ref Random random, 
        out int priority, 
        int maxResultCountOverride = 0)
    {
        using var activatedGroups = new NativeHashSet<int>(math.max(1, this.groups.Length), Allocator.Temp);
        int weaponCount = __CollectActivatedGroups(activeIndices, activatedGroups);
        priority = 0;
        foreach (var activeIndex in activeIndices)
        {
            ref var skill = ref skills[activeIndex.value];
            priority = math.max(priority, skill.priority);
        }

        int i, j, numGroups, numActiveIndices = activeIndices.Length;
        SkillWeight weight;
        var weights = new UnsafeHashMap<int, SkillWeight>(1, Allocator.Temp);

        weight.value = 0.0f;
        for (i = 0; i < numActiveIndices; ++i)
        {
            j = activeIndices[i].value;
            if(j == -1)
                continue;

            ref var skill = ref skills[j];
            if(skill.groupIndex == -1 || 
               !__IsInGroup(skill.groupIndex, groups, out weight.damageScale))
                continue;
                
            if (skill.isInactive && !__CanActivateGroup(skill.groupIndex, activatedGroups, weaponCount))
                continue;

            weight.activeIndex = i;
            weights.TryAdd(skill.groupIndex, weight);
        }

        bool isFree = weights.Count < maxActiveCount;
        int k, index;
        for (i = 0; i < numActiveIndices; ++i)
        {
            j = activeIndices[i].value;
            if (j == -1)
                continue;

            ref var skill = ref skills[j];
            if (skill.priority != priority)
                continue;

            numGroups = skill.skillGroupIndices.Length;
            for (j = 0; j < numGroups; ++j)
            {
                ref var group = ref skillGroups[skill.skillGroupIndices[j]];
                if (!weights.TryGetValue(group.index, out weight))
                {
                    if (isFree)
                    {
                        index = -1;
                        weight.activeIndex = -1;
                        for (k = 0; k < numActiveIndices; ++k)
                        {
                            index = activeIndices[k].value;
                            if(index == -1)
                                continue;
                            
                            if (skills[index].groupIndex == group.index)
                            {
                                weight.activeIndex = k;

                                break;
                            }
                        }
                        
                        if(weight.activeIndex != -1 && 
                           __GetSkillIndices(group.index, index).Length < 1 || 
                           !__IsInGroup(group.index, groups, out weight.damageScale))
                            continue;
                        
                        weight.value = 0.0f;
                    }
                    else
                        continue;
                }

                if ((weight.activeIndex == -1 || skills[activeIndices[weight.activeIndex].value].isInactive) &&
                    !__CanActivateGroup(group.index, activatedGroups, weaponCount))
                    continue;

                weight.value += group.weight;
                weights[group.index] = weight;
            }
        }

        if (priority == 0)
        {
            numGroups = this.groups.Length;
            for (i = 0; i < numGroups; ++i)
            {
                ref var group = ref this.groups[i];

                if (weights.TryGetValue(i, out weight))
                {
                    if(weight.value > math.FLT_MIN_NORMAL)
                        continue;
                    
                    index = weight.activeIndex == -1 ? -1 : activeIndices[weight.activeIndex].value;
                }
                else if (isFree)
                {
                    index = -1;
                    weight.activeIndex = -1;
                    for (j = 0; j < numActiveIndices; ++j)
                    {
                        index = activeIndices[j].value;
                        if(index == -1)
                            continue;
                            
                        if (skills[index].groupIndex == i)
                        {
                            weight.activeIndex = j;

                            break;
                        }
                    }
                }
                else
                    continue;
                
                if(weight.activeIndex != -1 && 
                   __GetSkillIndices(i, index).Length < 1 || 
                   !__IsInGroup(i, groups, out weight.damageScale))
                    continue;
                
                if ((weight.activeIndex == -1 || skills[activeIndices[weight.activeIndex].value].isInactive) &&
                    !__CanActivateGroup(i, activatedGroups, weaponCount))
                    continue;

                weight.value = group.weight;

                weights[i] = weight;
            }
        }

        int numWeights = weights.Count;
        var groupSkillWeights = new NativeList<GroupSkillWeight>(numWeights, Allocator.Temp);
        float totalWeight = 0.0f;
        GroupSkillWeight groupSkillWeight;
        foreach (var pair in weights)
        {
            groupSkillWeight.groupIndex = pair.Key;

            groupSkillWeight.value = pair.Value;
            if (groupSkillWeight.value.value > math.FLT_MIN_NORMAL &&
                __GetSkillIndices(groupSkillWeight.groupIndex,
                    groupSkillWeight.value.activeIndex == -1 ? -1 : activeIndices[groupSkillWeight.value.activeIndex].value).Length > 0)
            {
                groupSkillWeights.Add(groupSkillWeight);

                totalWeight += groupSkillWeight.value.value;
            }
        }

        numWeights = groupSkillWeights.Length;
        if (numWeights > 0)
        {
            int numResults = priority < priorities.Length ? math.max(priorities[priority].maxResultCount, 1) : int.MaxValue;
            
            if (priority == 0 && maxResultCountOverride > 0 && maxResultCountOverride < numResults)
                numResults = maxResultCountOverride;

            groupSkillWeights.Sort();

            LevelSkill result;
            //result.priority = priority;
            int numSkillIndices;
            if (numResults < numWeights)
            {
                int count = numResults;
                float minWeight = groupSkillWeights[numResults - 1].value.value;
                for (i = numWeights - 1; i >= count; --i)
                {
                    groupSkillWeight = groupSkillWeights[i];
                    if (groupSkillWeight.value.value < minWeight)
                        totalWeight -= groupSkillWeight.value.value;
                    else
                        break;
                }

                numWeights = i + 1;

                for (i = 0; i < count; ++i)
                {
                    groupSkillWeight = groupSkillWeights[i];
                    if (groupSkillWeight.value.value > minWeight)
                    {
                        result.damageScale = groupSkillWeight.value.damageScale;
                        result.activeIndex = groupSkillWeight.value.activeIndex;
                        result.originIndex =
                            result.activeIndex == -1 ? -1 : activeIndices[result.activeIndex].value;
                        ref var skillIndices = ref __GetSkillIndices(groupSkillWeight.groupIndex,
                            result.originIndex);
                        numSkillIndices = math.min(skillIndices.Length, numResults);
                        for (j = 0; j < numSkillIndices; ++j)
                        {
                            result.index = skillIndices[j];
                            
                            result.damageScale = LevelSkillOpcode.Apply(opcodes, result.index, result.damageScale);

                            results.Add(result);
                        }

                        numResults -= numSkillIndices;
                        if (numResults > 0)
                        {
                            weights.Remove(groupSkillWeight.groupIndex);
                            totalWeight -= groupSkillWeight.value.value;
                        }
                        else
                            break;
                    }
                    else
                        break;
                }

                if (numResults > 0)
                {
                    /*float currentWeight;
                    for (i = numWeights - 1; i >= numResults; --i)
                    {
                        currentWeight = groupSkillWeights[i].value.value;
                        if (currentWeight < minWeight)
                            totalWeight -= currentWeight;
                        else
                            break;
                    }

                    ++i;
                    groupSkillWeights.RemoveRange(i, numWeights - i);
                    numWeights = groupSkillWeights.Length;*/

                    count = numResults;
                    int weightOffset = i;
                    float chance;
                    for (i = 0; i < count; ++i)
                    {
                        chance = random.NextFloat() * totalWeight;
                        for (j = weightOffset; j < numWeights; ++j)
                        {
                            groupSkillWeight = groupSkillWeights[j];
                            if (!weights.ContainsKey(groupSkillWeight.groupIndex))
                                continue;

                            if (groupSkillWeight.value.value < chance)
                                chance -= groupSkillWeight.value.value;
                            else
                            {
                                result.damageScale = groupSkillWeight.value.damageScale;
                                result.activeIndex = groupSkillWeight.value.activeIndex;
                                result.originIndex =
                                    result.activeIndex == -1 ? -1 : activeIndices[result.activeIndex].value;
                                ref var skillIndices = ref __GetSkillIndices(groupSkillWeight.groupIndex,
                                    result.originIndex);
                                numSkillIndices = math.min(skillIndices.Length, numResults);
                                for (k = 0; k < numSkillIndices; ++k)
                                {
                                    result.index = skillIndices[k];

                                    result.damageScale = LevelSkillOpcode.Apply(opcodes, result.index, result.damageScale);

                                    results.Add(result);
                                }

                                numResults -= numSkillIndices;
                                if (numResults > 0)
                                {
                                    weights.Remove(groupSkillWeight.groupIndex);
                                    totalWeight -= groupSkillWeight.value.value;
                                }

                                break;
                            }
                        }

                        UnityEngine.Assertions.Assert.IsTrue(j < numWeights);

                        if (numResults < 1)
                            break;
                    }
                }
            }
            else
            {
                for (i = 0; i < numWeights; ++i)
                {
                    groupSkillWeight = groupSkillWeights[i];
                    result.damageScale = groupSkillWeight.value.damageScale;
                    result.activeIndex = groupSkillWeight.value.activeIndex;
                    result.originIndex =
                        result.activeIndex == -1 ? -1 : activeIndices[result.activeIndex].value;
                    ref var skillIndices = ref __GetSkillIndices(groupSkillWeight.groupIndex,
                        result.originIndex);
                    numSkillIndices = math.min(skillIndices.Length, numResults);
                    for (j = 0; j < numSkillIndices; ++j)
                    {
                        result.index = skillIndices[j];

                        result.damageScale = LevelSkillOpcode.Apply(opcodes, result.index, result.damageScale);

                        results.Add(result);
                    }

                    if (numResults > numSkillIndices)
                        numResults -= numSkillIndices;
                    else
                        break;
                }
            }
        }

        groupSkillWeights.Dispose();
        weights.Dispose();
    }

    private int __CollectActivatedGroups(
        in NativeArray<SkillActiveIndex> activeIndices, NativeHashSet<int> activatedGroups)
    {
        int weaponCount = 0;
        foreach (var active in activeIndices)
        {
            if ((uint)active.value >= (uint)skills.Length)
                continue;

            ref var skill = ref skills[active.value];
            if (skill.isInactive || (uint)skill.groupIndex >= (uint)groups.Length ||
                !activatedGroups.Add(skill.groupIndex))
                continue;

            if (!groups[skill.groupIndex].isBackpack)
                ++weaponCount;
        }

        return weaponCount;
    }

    private bool __CanActivateGroup(int groupIndex, NativeHashSet<int> activatedGroups, int weaponCount)
    {
        // 主武器占 1 个名额，卡牌最多 4 个，另为必选背包保留 1 个名额。
        return activatedGroups.Count < 6 && (groups[groupIndex].isBackpack || weaponCount < 5);
    }

    private static bool __IsInGroup(int groupIndex, in NativeArray<LevelSkillGroup> groups, out float damageScale)
    {
        damageScale = 1.0f;
        
        bool result = true;
        if (groups.IsCreated && groups.Length > 0)
        {
            result = false;
            foreach (var group in groups)
            {
                if (group.value == groupIndex)
                {
                    damageScale = group.damageScale;

                    result = true;

                    break;
                }
            }
        }

        return result;
    }

    private ref BlobArray<int> __GetSkillIndices(int groupIndex, int skillIndex)
    {
        if (skillIndex == -1)
            return ref groups[groupIndex].firstSkillIndices;

        return ref skills[skillIndex].nextSkillIndices;
    }
}

public struct LevelSkillNameDefinition
{
    public BlobArray<FixedString32Bytes> groups;
    public BlobArray<FixedString32Bytes> skills;
}

public struct LevelSkillDefinitionData : IComponentData
{
    public BlobAssetReference<LevelSkillDefinition> definition;
}

public struct LevelSkillNameDefinitionData : IComponentData
{
    public BlobAssetReference<LevelSkillNameDefinition> definition;
}

public struct LevelSkillVersion : IComponentData
{
    public int value;
    public int index;
    public int count;
    public int priority;
    public int selection;
    public float timeScale;
    public Entity entity;
}

public struct LevelSkill : IBufferElementData, IEnableableComponent
{
    public int index;
    public int originIndex;
    public int activeIndex;
    public float damageScale;

    public LevelSkill(ref DataStreamReader reader, StreamCompressionModel streamCompressionModel)
    {
        index = reader.ReadPackedInt(streamCompressionModel);
        originIndex = reader.ReadPackedInt(streamCompressionModel);
        activeIndex = reader.ReadPackedInt(streamCompressionModel);
        damageScale = reader.ReadPackedFloat(streamCompressionModel);
        
        //UnityEngine.Debug.LogError($"Read {this}");
    }

    public void Write(ref DataStreamWriter writer, StreamCompressionModel streamCompressionModel)
    {
        writer.WritePackedInt(index, streamCompressionModel);
        writer.WritePackedInt(originIndex, streamCompressionModel);
        writer.WritePackedInt(activeIndex, streamCompressionModel);
        writer.WritePackedFloat(damageScale, streamCompressionModel);
        
        //UnityEngine.Debug.LogError($"Write {this}");
    }

    public void Apply(ref NativeList<SkillActiveIndex> activeIndices)
    {
        if (activeIndex == -1)
        {
            SkillActiveIndex activeIndex;
            activeIndex.value = index;
            activeIndex.damageScale = damageScale;

            activeIndices.Add(activeIndex);
        }
        else
        {
            ref var temp = ref activeIndices.ElementAt(activeIndex);
            
            if(originIndex != temp.value)
                UnityEngine.Debug.LogError($"LevelSkill {index}: {originIndex} != {temp.value}");
            //UnityEngine.Assertions.Assert.AreEqual(originIndex, temp.value);
            
            temp.value = index;
            temp.damageScale = damageScale;
        }
    }

    public void Apply(
        //double time, 
        ref DynamicBuffer<SkillActiveIndex> activeIndices, 
        ref DynamicBuffer<BulletStatus> bulletStates,
        //ref BulletDefinition bulletDefinition, 
        ref SkillDefinition skillDefinition)
    {
        if (activeIndex == -1)
        {
            SkillActiveIndex activeIndex;
            activeIndex.value = index;
            activeIndex.damageScale = damageScale;

            activeIndices.Add(activeIndex);
        }
        else
        {
            ref var temp = ref activeIndices.ElementAt(activeIndex);
            
            if(originIndex != temp.value)
                UnityEngine.Debug.LogError($"LevelSkill {index}: {originIndex} != {temp.value}");
            //UnityEngine.Assertions.Assert.AreEqual(originIndex, temp.value);

            temp.value = index;
            temp.damageScale = damageScale;
            
            ref var skill = ref skillDefinition.skills[index];
            int bulletIndex, numBullets = skill.bulletIndices.Length;
            for (int i = 0; i < numBullets; ++i)
            {
                bulletIndex = skillDefinition.bullets[skill.bulletIndices[i]].index;
                if(bulletIndex < bulletStates.Length)
                    bulletStates[bulletIndex] = default;
                /*ref var bulletStatus = ref bulletStates.ElementAt(bulletIndex);
                ref var bullet = ref bulletDefinition.bullets[bulletIndex];
                bulletStatus.cooldown = time + bullet.startTime;
                bulletStatus.count = 0;
                bulletStatus.times = bullet.times;
                bulletStatus.version = 0;*/
            }
        }
    }

    public static void Apply(
        in NativeList<int> selectedIndices, 
        in DynamicBuffer<LevelSkill> instances, 
        ref DynamicBuffer<SkillActiveIndex> activeIndices, 
        ref DynamicBuffer<BulletStatus> bulletStates,
        ref SkillDefinition skillDefinition, 
        ref NativeList<int> originSkillIndices)
    {
        //bulletStates.Clear();
        
        int numSelectedIndices = selectedIndices.Length;
        /*foreach (var activeIndex in activeIndices)
            originSkillIndices.Add(activeIndex.value);*/
        
        LevelSkill instance;
        for(int i = 0; i < numSelectedIndices; ++i)
        {
            instance = instances[selectedIndices[i]];
            
            if (instance.activeIndex != -1)
                originSkillIndices.Add(activeIndices[instance.activeIndex].value);

            instance.Apply(ref activeIndices, ref bulletStates, ref skillDefinition);
        }
    }

    public override string ToString()
    {
        return $"LevelSkill({index},{originIndex},{activeIndex},{damageScale})";
    }
}

public struct LevelSkillMask : IBufferElementData
{
    public int index;

    public static bool Contains(int index, in NativeArray<LevelSkillMask> masks)
    {
        foreach (var mask in masks)
        {
            if(mask.index == index)
                return true;
        }

        return false;
    }
}

public struct LevelSkillGroup : IBufferElementData
{
    public int value;

    public float damageScale;
}

public struct LevelSkillOpcode : IBufferElementData
{
    public enum Type
    {
        Add, 
        Mul
    }

    public Type type;
    public int index;
    public float value;

    public static float Apply(in NativeArray<LevelSkillOpcode> opcodes, int skillIndex, float value)
    {
        if (opcodes.IsCreated)
        {
            foreach (var opcode in opcodes)
            {
                if (opcode.index != skillIndex)
                    continue;

                switch (opcode.type)
                {
                    case Type.Add:
                        value += opcode.value;
                        break;
                    case Type.Mul:
                        value *= opcode.value;
                        break;
                }
            }
        }

        return value;
    }
}
