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

        /// <summary>Private iCalendar (.ics) address, e.g. the LMS calendar, synced by the Sync button.</summary>
        public string CalendarFeedUrl { get; set; }

        /// <summary>Gemini model that reads pictures; null uses the default.</summary>
        public string GeminiModel { get; set; }

        /// <summary>Gmail messages Sync has already looked at, so it reads each one only once.</summary>
        public List<string> ReadMailIds { get; set; } = new();

        public System.DateTime? LastFeedSync { get; set; }

        /// <summary>UIDs of imported events you deleted or cleared, so a sync does not add them back.</summary>
        public List<string> DismissedFeedIds { get; set; } = new();
    }
}
