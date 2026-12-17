namespace Game.Domain;

/// <summary>
/// 도메인 계층의 난수 추상화.
/// 결정론적 단위 테스트를 위해 시드 기반 구현 또는 테스트 스텁을 주입할 수 있다.
/// </summary>
public interface IRandom
{
    /// <summary>
    /// 0 이상 <paramref name="maxValue"/> 미만의 무작위 정수를 반환한다.
    /// </summary>
    int Next(int maxValue);
}

public sealed class SystemRandom : IRandom
{
    private readonly Random _random;

    public SystemRandom()
        : this(Random.Shared)
    {
    }

    public SystemRandom(int seed)
        : this(new Random(seed))
    {
    }

    public SystemRandom(Random random)
    {
        _random = random ?? throw new ArgumentNullException(nameof(random));
    }

    public int Next(int maxValue)
    {
        if (maxValue <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxValue), maxValue, "maxValue는 0보다 커야 합니다.");
        }

        return _random.Next(maxValue);
    }
}
