using System;
using System.Collections.Generic;

namespace KanbanDashboard.Models
{
    /// <summary>The to-do list planned for one day in the Daily view.</summary>
    public class DailyPlan
    {
        public DateTime Date { get; set; }

        public List<DailyItem> Items { get; set; } = new();

        /// <summary>
        /// Set once the previous day's unfinished items were carried over, so it happens only once.
        /// </summary>
        public DateTime? CarriedFrom { get; set; }
    }

    public class DailyItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Free text, or the task's title at the time it was added (kept if the task is deleted).</summary>
        public string Text { get; set; } = string.Empty;

        /// <summary>The board task this item refers to, if it was picked from the board.</summary>
        public Guid? TaskId { get; set; }

        /// <summary>Left unfinished on an earlier day and moved into this day's plan.</summary>
        public bool Carried { get; set; }

        /// <summary>For a board task this mirrors the task, and is kept after the task is cleared.</summary>
        public bool Done { get; set; }

        public DateTime? DoneAt { get; set; }
    }
}
