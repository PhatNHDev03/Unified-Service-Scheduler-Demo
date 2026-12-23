namespace Keyloop.Scheduler.Infrastructure;

/// <summary>Which store the application was wired to, in words fit for a log: never credentials.</summary>
public sealed record StoreDescription(string Name);
