using System.Collections.Generic;

namespace KanbanDashboard.Models
{
    public class AppData
    {
        public List<TaskItem> Tasks { get; set; } = new();

        public AppTheme Theme { get; set; } = AppTheme.CatppuccinFrappe();

        /// <summary>The view shown last: "Board", "Calendar" or "Daily".</summary>
        public string View { get; set; }

        /// <summary>Older setting kept so files saved by earlier versions open in the right view.</summary>
        public bool ShowCalendar { get; set; }

        public List<DailyPlan> DailyPlans { get; set; } = new();
    }
}
