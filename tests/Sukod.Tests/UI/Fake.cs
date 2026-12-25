using System.Reflection;

namespace Sukod.Tests;

/// <summary>Stands in for an interface of the framework. The answer gets the member's name and arguments.</summary>
public class Fake : DispatchProxy
{
    private Func<string, object?[], object?> _answer = null!;

    public static T Of<T>(Func<string, object?[], object?> answer) where T : class
    {
        var fake = Create<T, Fake>();
        ((Fake)(object)fake)._answer = answer;
        return fake;
    }

    protected override object? Invoke(MethodInfo? member, object?[]? arguments) => _answer(member!.Name, arguments ?? []);
}
