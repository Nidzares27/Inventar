using Inventar.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Inventar.Data
{
    public class ApplicationDbContext : IdentityDbContext<AppUser>
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : base(options)
        {
        }
        public DbSet<Tepih> Tepisi { get; set; }
        public DbSet<Prodaja> Prodaje { get; set; }
        public DbSet<Kupac> Kupci { get; set; }
        public DbSet<Placanje> Placanja { get; set; }
        public DbSet<Dug> Dugovanja { get; set; }
        public DbSet<CustomerProductRabat> CustomerProductRabats { get; set; }
        public DbSet<WarehouseProductPurchasePrice> WarehouseProductPurchasePrices { get; set; }
        public DbSet<AdminNotification> AdminNotifications { get; set; }
        public DbSet<PurchaseSubmission> PurchaseSubmissions { get; set; }
        public DbSet<DailySalesCompletion> DailySalesCompletions { get; set; }
        public DbSet<CustomerProductRefund> CustomerProductRefunds { get; set; }
        public DbSet<CustomerProductReturn> CustomerProductReturns { get; set; }
        public DbSet<LiveCartDisplayDevice> LiveCartDisplayDevices { get; set; }

        public DbSet<ProductImage> ProductImages { get; set; }
        public DbSet<Dzak> Dzaks { get; set; }
        public DbSet<ProdajaDzakAllocation> ProdajaDzakAllocations { get; set; }
        public DbSet<WebOrder> WebOrders { get; set; }
        public DbSet<WebOrderItem> WebOrderItems { get; set; }
        public DbSet<WebOrderStatusHistory> WebOrderStatusHistory { get; set; }
        public DbSet<InventoryReservation> InventoryReservations { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<AppUser>(entity =>
            {
                entity.Property(user => user.CanViewSales).HasDefaultValue(false);
                entity.Property(user => user.CanViewSimilarProductPrice).HasDefaultValue(false);
                entity.Property(user => user.CanViewKasmirWarehouse).HasDefaultValue(true);
                entity.Property(user => user.CanViewNagradaWarehouse).HasDefaultValue(true);
                entity.Property(user => user.CanViewUnitProducts).HasDefaultValue(true);
                entity.Property(user => user.CanViewM2Products).HasDefaultValue(true);
            });

            builder.Entity<Tepih>(entity =>
            {
                entity.Property(x => x.Price).HasColumnType("decimal(18,2)");
                entity.Property(x => x.GeneralRabat).HasPrecision(5, 2).HasDefaultValue(0m);
                entity.Property(x => x.OnlinePrice).HasColumnType("decimal(18,2)");
                entity.Property(x => x.Shape).HasMaxLength(100).HasDefaultValue(Tepih.DefaultShapeValue);
                entity.Property(x => x.Warehouse).HasMaxLength(20);
                entity.Property(x => x.IsLaterProduct).HasDefaultValue(false);
                entity.ToTable(table => table.HasCheckConstraint(
                    "CK_Tepisi_Warehouse",
                    "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')"));
                entity.Property(x => x.RowVersion).IsRowVersion();
                entity.HasIndex(x => x.Slug).IsUnique().HasFilter("[Slug] IS NOT NULL");
                entity.HasIndex(x => x.UnID).IsUnique().HasFilter("[UnID] IS NOT NULL");
            });

            builder.Entity<Prodaja>().Property(x => x.Rabat).HasPrecision(5, 2);
            builder.Entity<CustomerProductRabat>().Property(x => x.Rabat).HasPrecision(5, 2);

            builder.Entity<AdminNotification>(entity =>
            {
                entity.Property(notification => notification.NotificationKey).IsRequired().HasMaxLength(160);
                entity.Property(notification => notification.Type).IsRequired().HasMaxLength(40);
                entity.Property(notification => notification.CustomerFullName).HasMaxLength(50);
                entity.Property(notification => notification.ProductName).HasMaxLength(50);
                entity.Property(notification => notification.ProductNumber).HasMaxLength(20);
                entity.Property(notification => notification.ActorFullName).HasMaxLength(100);
                entity.Property(notification => notification.Details).HasMaxLength(500);
                entity.HasIndex(notification => notification.NotificationKey).IsUnique();
                entity.HasIndex(notification => new { notification.ReadUtc, notification.CreatedUtc });
            });

            builder.Entity<PurchaseSubmission>(entity =>
            {
                entity.Property(submission => submission.Token).IsRequired().HasMaxLength(32);
                entity.Property(submission => submission.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.HasIndex(submission => submission.Token).IsUnique();
                entity.HasIndex(submission => submission.CreatedUtc);
            });

            builder.Entity<DailySalesCompletion>(entity =>
            {
                entity.Property(completion => completion.CustomerFullName).IsRequired().HasMaxLength(50);
                entity.Property(completion => completion.SaleDate).HasColumnType("date");
                entity.Property(completion => completion.CompletedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.HasIndex(completion => new
                {
                    completion.SaleDate,
                    completion.CustomerFullName,
                    completion.CompletedThroughSaleId
                });
                entity.HasMany(completion => completion.Sales)
                    .WithOne(sale => sale.DailySalesCompletion)
                    .HasForeignKey(sale => sale.DailySalesCompletionId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<CustomerProductRefund>(entity =>
            {
                entity.Property(refund => refund.CustomerFullName).IsRequired().HasMaxLength(50);
                entity.Property(refund => refund.RefundAmount).HasColumnType("decimal(18,2)");
                entity.Property(refund => refund.Price).HasColumnType("decimal(18,4)");
                entity.Property(refund => refund.Rabat).HasPrecision(5, 2);
                entity.Property(refund => refund.Warehouse).HasMaxLength(20);
                entity.Property(refund => refund.ProductNumber).IsRequired().HasMaxLength(20);
                entity.Property(refund => refund.ProductName).IsRequired().HasMaxLength(50);
                entity.Property(refund => refund.ProductModel).HasMaxLength(30);
                entity.Property(refund => refund.ProductColor).HasMaxLength(40);
                entity.HasIndex(refund => new { refund.CustomerFullName, refund.ReturnedAt });
                entity.HasIndex(refund => new { refund.TepihId, refund.ReturnedAt });
                entity.HasOne(refund => refund.Tepih)
                    .WithMany(product => product.CustomerProductRefunds)
                    .HasForeignKey(refund => refund.TepihId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<CustomerProductReturn>(entity =>
            {
                entity.Property(returnRecord => returnRecord.CustomerFullName).IsRequired().HasMaxLength(50);
                entity.Property(returnRecord => returnRecord.ReturnedBy).HasMaxLength(100);
                entity.Property(returnRecord => returnRecord.ReturnedValue).HasColumnType("decimal(18,2)");
                entity.Property(returnRecord => returnRecord.Price).HasColumnType("decimal(18,4)");
                entity.Property(returnRecord => returnRecord.Rabat).HasPrecision(5, 2);
                entity.Property(returnRecord => returnRecord.Warehouse).HasMaxLength(20);
                entity.Property(returnRecord => returnRecord.ProductNumber).IsRequired().HasMaxLength(20);
                entity.Property(returnRecord => returnRecord.ProductName).IsRequired().HasMaxLength(50);
                entity.Property(returnRecord => returnRecord.ProductModel).HasMaxLength(30);
                entity.Property(returnRecord => returnRecord.ProductColor).HasMaxLength(40);
                entity.Property(returnRecord => returnRecord.UndoneBy).HasMaxLength(100);
                entity.HasIndex(returnRecord => new { returnRecord.ReturnedAt, returnRecord.CustomerFullName });
                entity.HasIndex(returnRecord => returnRecord.ReturnBatchId);
                entity.HasIndex(returnRecord => returnRecord.SourceSaleId);
                entity.HasIndex(returnRecord => returnRecord.CustomerProductRefundId);
                entity.HasOne(returnRecord => returnRecord.CustomerProductRefund)
                    .WithMany()
                    .HasForeignKey(returnRecord => returnRecord.CustomerProductRefundId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<LiveCartDisplayDevice>(entity =>
            {
                entity.Property(device => device.DeviceToken).IsRequired().HasMaxLength(96);
                entity.Property(device => device.PairingToken).HasMaxLength(96);
                entity.Property(device => device.DisplayName).HasMaxLength(80);
                entity.HasIndex(device => device.DeviceToken).IsUnique();
                entity.HasIndex(device => device.PairingToken).IsUnique().HasFilter("[PairingToken] IS NOT NULL");
                entity.HasIndex(device => new { device.PairedUtc, device.LastSeenUtc });
            });

            builder.Entity<ProductImage>(entity =>
            {
                entity.ToTable("ProductImages", "commerce");
                entity.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.Property(x => x.MediaType).HasMaxLength(20).HasDefaultValue("image");
                entity.HasIndex(x => new { x.TepihId, x.SortOrder });
                entity.HasIndex(x => new { x.TepihId, x.IsPrimary });
                entity.HasOne(x => x.Tepih)
                    .WithMany(x => x.ProductImages)
                    .HasForeignKey(x => x.TepihId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Dzak>(entity =>
            {
                entity.Property(x => x.Sacks).IsRequired();
                entity.Property(x => x.Quantity).IsRequired();
                entity.Property(x => x.SackCapacity).IsRequired();
                entity.Property(x => x.Warehouse).HasMaxLength(20);
                entity.ToTable(table => table.HasCheckConstraint(
                    "CK_Dzaks_Warehouse",
                    "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')"));
                entity.HasOne(x => x.Tepih)
                    .WithMany(x => x.Dzaks)
                    .HasForeignKey(x => x.TepihId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<WebOrder>(entity =>
            {
                entity.ToTable("WebOrders", "commerce");
                entity.Property(x => x.ItemsTotal).HasColumnType("decimal(18,2)");
                entity.Property(x => x.ShippingTotal).HasColumnType("decimal(18,2)");
                entity.Property(x => x.DiscountTotal).HasColumnType("decimal(18,2)");
                entity.Property(x => x.GrandTotal).HasColumnType("decimal(18,2)");
                entity.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.Property(x => x.RowVersion).IsRowVersion();
                entity.HasIndex(x => x.OrderNumber).IsUnique();
                entity.HasIndex(x => new { x.Status, x.CreatedUtc });
            });

            builder.Entity<WebOrderItem>(entity =>
            {
                entity.ToTable("WebOrderItems", "commerce");
                entity.Property(x => x.UnitPrice).HasColumnType("decimal(18,2)");
                entity.Property(x => x.LineTotal).HasColumnType("decimal(18,2)");
                entity.HasOne(x => x.WebOrder)
                    .WithMany(x => x.Items)
                    .HasForeignKey(x => x.WebOrderId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.Tepih)
                    .WithMany(x => x.WebOrderItems)
                    .HasForeignKey(x => x.TepihId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<WebOrderStatusHistory>(entity =>
            {
                entity.ToTable("WebOrderStatusHistory", "commerce");
                entity.Property(x => x.ChangedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.HasIndex(x => new { x.WebOrderId, x.ChangedUtc });
                entity.HasOne(x => x.WebOrder)
                    .WithMany(x => x.StatusHistory)
                    .HasForeignKey(x => x.WebOrderId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<InventoryReservation>(entity =>
            {
                entity.ToTable("InventoryReservations", "commerce");
                entity.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                entity.HasIndex(x => new { x.TepihId, x.Status });
                entity.HasIndex(x => new { x.WebOrderId, x.Status });
                entity.HasOne(x => x.WebOrder)
                    .WithMany(x => x.Reservations)
                    .HasForeignKey(x => x.WebOrderId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.WebOrderItem)
                    .WithMany(x => x.Reservations)
                    .HasForeignKey(x => x.WebOrderItemId)
                    .OnDelete(DeleteBehavior.NoAction);
                entity.HasOne(x => x.Tepih)
                    .WithMany(x => x.InventoryReservations)
                    .HasForeignKey(x => x.TepihId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<Prodaja>(entity =>
            {
                entity.Property(x => x.Price).HasColumnType("decimal(18,4)");
                entity.Property(x => x.DirectSaleOriginalTotal).HasColumnType("decimal(18,2)");
                entity.Property(x => x.IsDiaryAlertEligible).HasDefaultValue(false);
                entity.Property(x => x.IsReservation).HasDefaultValue(false);
                // Reservations are intentionally invisible to all existing sales, report and
                // export queries. Reservation screens opt in with IgnoreQueryFilters().
                entity.HasQueryFilter(sale => !sale.IsReservation);
            });

            builder.Entity<ProdajaDzakAllocation>(entity =>
            {
                entity.Property(x => x.Warehouse).HasMaxLength(20);
                entity.ToTable(table => table.HasCheckConstraint(
                    "CK_ProdajaDzakAllocations_Warehouse",
                    "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')"));
                entity.HasOne(x => x.Prodaja)
                    .WithMany(x => x.DzakAllocations)
                    .HasForeignKey(x => x.ProdajaId)
                    .OnDelete(DeleteBehavior.Cascade);
                // Keep child allocations aligned with the reservation filter on their required sale.
                // This prevents EF from materializing an allocation when its parent is hidden.
                entity.HasQueryFilter(allocation => !allocation.Prodaja.IsReservation);
            });

            builder.Entity<Dug>(entity =>
            {
                entity.Property(x => x.DebtAmount).HasColumnType("decimal(18,2)");
            });

            builder.Entity<Kupac>(entity =>
            {
                entity.Property(x => x.LeftToPay).HasColumnType("decimal(18,2)");
            });

            builder.Entity<CustomerProductRabat>(entity =>
            {
                entity.Property(x => x.CustomerFullName).HasMaxLength(50).IsRequired();
                entity.Property(x => x.ProductNumber).HasMaxLength(20).IsRequired();
                entity.Property(x => x.ProductName).HasMaxLength(50).IsRequired();
                entity.Property(x => x.ProductSize).HasMaxLength(30);
                entity.HasIndex(x => new { x.CustomerFullName, x.ProductNumber, x.ProductName, x.ProductSize })
                    .IsUnique()
                    .HasFilter(null);
            });

            builder.Entity<WarehouseProductPurchasePrice>(entity =>
            {
                entity.Property(x => x.Warehouse).HasMaxLength(20).IsRequired();
                entity.Property(x => x.ProductNumber).HasMaxLength(20).IsRequired();
                entity.Property(x => x.ProductName).HasMaxLength(50).IsRequired();
                entity.Property(x => x.PurchasePrice).HasColumnType("decimal(18,2)");
                entity.Property(x => x.RowVersion).IsRowVersion();
                entity.HasIndex(x => new { x.Warehouse, x.ProductNumber, x.ProductName }).IsUnique();
                entity.ToTable(table => table.HasCheckConstraint(
                    "CK_WarehouseProductPurchasePrices_Warehouse",
                    "[Warehouse] IN (N'Kašmir', N'Nagrada')"));
            });

            builder.Entity<Placanje>(entity =>
            {
                entity.Property(x => x.Amount).HasColumnType("decimal(18,2)");
            });
        }
    }
}
