namespace CoWork.Core;

/// <summary>
/// When CoWork pops up. Only for things meant for you: a private message, an @mention, or something in a job you're
/// working in (a drawing of that job is open). Everything else - General, other jobs, friends coming online, updates -
/// goes to the command line and the unread counts instead.
/// </summary>
public static class PopupRules
{
    /// <summary>The job number of a job room ("job-241796"), or null.</summary>
    public static string? JobOfRoom(string roomId) => roomId.StartsWith("job-", StringComparison.Ordinal) ? roomId[4..] : null;

    /// <summary>Whether a chat message should pop up.</summary>
    public static bool ForMessage(string roomId, bool mentioned, IEnumerable<string> myJobs) =>
        mentioned || Rooms.IsPrivate(roomId) || roomId.StartsWith("teams:", StringComparison.Ordinal)
        || (JobOfRoom(roomId) is { } job && myJobs.Contains(job));

    /// <summary>
    /// Do not disturb, except your jobs: a message counts only if it's in the chat of a job you're working in, or it's a
    /// private message from someone who has a drawing of one of your jobs open. @mentions elsewhere don't count.
    /// </summary>
    public static bool ForMessageInMyJobs(string roomId, IEnumerable<string> myJobs, IEnumerable<string>? senderDrawings)
    {
        var jobs = myJobs as ISet<string> ?? new HashSet<string>(myJobs);
        if (jobs.Count == 0) return false;
        if (JobOfRoom(roomId) is { } job) return jobs.Contains(job);
        return Rooms.IsPrivate(roomId) && senderDrawings != null && JobsOf(senderDrawings).Overlaps(jobs);
    }

    /// <summary>The jobs you're working in: those of the drawings you have open.</summary>
    public static HashSet<string> JobsOf(IEnumerable<string> openDrawings) =>
        new(openDrawings.Select(JobAlerts.JobOf).OfType<string>());
}
