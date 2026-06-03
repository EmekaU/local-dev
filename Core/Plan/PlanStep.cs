namespace Localdev.Plan;

/// <summary>Sealed record hierarchy for type-safe step dispatch.
/// Apply switches exhaustively on these types — adding a new step
/// type produces a compiler warning in every switch.</summary>
public abstract record PlanStep(string Name);

public sealed record StartServiceStep(string Name) : PlanStep(Name);
public sealed record StopServiceStep(string Name) : PlanStep(Name);
public sealed record CreateBucketStep(string Name, string BucketName) : PlanStep(Name);
public sealed record CreateQueueStep(string Name, string QueueName, bool Dlq) : PlanStep(Name);
public sealed record CreateTopicStep(string Name, string TopicName) : PlanStep(Name);
