using System;

namespace KanbanDashboard.Models
{
    public class TaskItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public string Title { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public DateTime? DueAt { get; set; }

        public BoardColumn Column { get; set; } = BoardColumn.Chill;

        public bool IsCompleted { get; set; }

        public DateTime? CompletedAt { get; set; }

        /// <summary>The column the task was finished from, so un-ticking it puts it back there.</summary>
        public BoardColumn? ColumnBeforeDone { get; set; }

        /// <summary>The calendar event's UID when the task was imported from a calendar feed.</summary>
        public string ExternalId { get; set; }

        /// <summary>
        /// Which calendar the task came from ("feed" for the Sync address, "file:name.ics" for an
        /// imported file), so syncing one calendar never removes another's tasks.
        /// Null on tasks imported before sources existed; those belong to the Sync address.
        /// </summary>
        public string ExternalSource { get; set; }

        /// <summary>Fingerprint of the event's content when last imported; the task is refreshed only when it changes.</summary>
        public string ExternalStamp { get; set; }

        public bool IsOverdue => DueAt.HasValue && !IsCompleted && DateTime.Now > DueAt.Value;

        public bool WasCompletedLate =>
            IsCompleted && DueAt.HasValue && CompletedAt.HasValue && CompletedAt.Value > DueAt.Value;

        public TimeSpan? TimeRemaining => DueAt.HasValue ? DueAt.Value - DateTime.Now : null;
    }
}
