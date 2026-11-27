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
        /// Set once the previous day's unfinished items were carried over (or the offer was
        /// dismissed), so the carry-over banner is not shown again.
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

        public bool Done { get; set; }

        public DateTime? DoneAt { get; set; }
    }
}
