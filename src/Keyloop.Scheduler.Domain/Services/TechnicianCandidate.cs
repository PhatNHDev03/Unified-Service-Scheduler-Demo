namespace Keyloop.Scheduler.Domain.Services;

/// <summary>
/// A qualified, free technician plus what the selection rule needs to rank them: how many <c>Confirmed</c> appointments
/// they already have on the dealership-local day, and how many skills they hold (spec 011: fewer skills = less specialised
/// in the sense of "less able to take other kinds of work", so they are used first).
/// </summary>
public sealed record TechnicianCandidate(Guid TechnicianId, int ConfirmedCountOnLocalDay, int SkillCount);
