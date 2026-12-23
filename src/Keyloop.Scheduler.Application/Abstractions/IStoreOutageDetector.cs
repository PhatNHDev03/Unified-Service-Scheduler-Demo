namespace Keyloop.Scheduler.Application.Abstractions;

/// <summary>
/// Tells "the database cannot take this request right now, retry later" from every other failure (spec 010). Only the
/// Infrastructure that talks to the store knows how it says that.
/// </summary>
public interface IStoreOutageDetector
{
    bool IsStoreUnavailable(Exception exception);
}
