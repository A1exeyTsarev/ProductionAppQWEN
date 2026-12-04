
    using System;
    using System.Collections.ObjectModel;

    namespace ProductionApp.Models
    {
        public class Product
        {
            public const string DefaultStatus = "В работе";

            public int ProductId { get; set; }
            public string Name { get; set; } = "";
            public string SerialNumber { get; set; } = "";
            public DateTime ReceivedDate { get; set; }
            public string Status { get; set; } = DefaultStatus;
            public string MalfunctionDesc { get; set; } = "";
            public string ActFilePath { get; set; } = "";
            public string ExternalInspection { get; set; } = "";
            public string FaultDetection { get; set; } = "";

            public int? CreatedByUserId { get; set; }
            public User? CreatedByUser { get; set; } = null!;

            public ObservableCollection<ProductComponent> Components { get; set; } = new ObservableCollection<ProductComponent>();
            public ObservableCollection<ProductServiceWork> ServiceWorks { get; set; } = new ObservableCollection<ProductServiceWork>();
            // Загружается отдельно (Include) — список пользователей, добавлявших/исправлявших изделие.
            public List<ProductHistory> HistoryEntries { get; set; } = new List<ProductHistory>();
        }
    }

