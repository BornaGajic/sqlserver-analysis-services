namespace SqlServerAnalysisServices.Attribute;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class)]
public class SkipDaxQueryParameterAttribute : System.Attribute
{
    public enum SkipCondition
    {
        SkipIfNull,
        Skip
    };

    public SkipCondition Condition { get; set; } = SkipCondition.Skip;
}
