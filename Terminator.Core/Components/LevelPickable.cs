using Unity.Collections;
using Unity.Entities;

public struct LevelPickableSkill : IComponentData, IEnableableComponent
{
    public int min;
    public int max;
    public int priorityToStyleIndex;
    public int selection;
    public float timeScale;
}

public struct LevelPickableItem : IComponentData, IEnableableComponent
{
    public FixedString32Bytes name;

    public int min;
    public int max;
}

public struct LevelSpawnSkillSelection : IComponentData
{
    public LevelPickableSkill skill;
}

public struct LevelGoldEggRequest : IComponentData
{
    public enum State : byte
    {
        Pending,
        Queued,
        Complete
    }

    public Entity player;
    public State state;
    public int rollCount;
}

public struct LevelGoldEggSkillPriority : IBufferElementData
{
    public int groupIndex;
    public int priority;
}
