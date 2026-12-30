using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

namespace QuantDesk.Modules.Infrastructure.Persistence;

public sealed class QuantDeskDbContext : DbContext
{
    public QuantDeskDbContext(DbContextOptions<QuantDeskDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserAvatar> UserAvatars => Set<UserAvatar>();
    public DbSet<Utilisateur> Utilisateurs => Set<Utilisateur>();
    public DbSet<ProfilJoueur> ProfilsJoueurs => Set<ProfilJoueur>();
    public DbSet<CompteTrading> ComptesTrading => Set<CompteTrading>();
    public DbSet<Portefeuille> Portefeuilles => Set<Portefeuille>();
    public DbSet<CashJournalEntry> CashJournal => Set<CashJournalEntry>();
    public DbSet<PositionAction> PositionsAction => Set<PositionAction>();
    public DbSet<EquityTradeSettlement> EquitySettlements => Set<EquityTradeSettlement>();
    public DbSet<EquityOrderReservation> EquityOrderReservations => Set<EquityOrderReservation>();
    public DbSet<ResearchProject> ResearchProjects =>
    Set<ResearchProject>();

public DbSet<SourceArchive> SourceArchives =>
    Set<SourceArchive>();

public DbSet<WorkspaceRevision> WorkspaceRevisions =>
    Set<WorkspaceRevision>();

public DbSet<RunConfiguration> RunConfigurations =>
    Set<RunConfiguration>();

public DbSet<DatasetAttachment> DatasetAttachments =>
    Set<DatasetAttachment>();

    public DbSet<ResearchExecution> ResearchExecutions => Set<ResearchExecution>();

    public DbSet<ResearchExecutionWorker> ResearchExecutionWorkers => Set<ResearchExecutionWorker>();
    public DbSet<ResearchExecutionAttempt> ResearchExecutionAttempts => Set<ResearchExecutionAttempt>();
    public DbSet<ResearchWorkerClaimReceipt> ResearchWorkerClaimReceipts => Set<ResearchWorkerClaimReceipt>();
    public DbSet<ResearchWorkerRenewalReceipt> ResearchWorkerRenewalReceipts => Set<ResearchWorkerRenewalReceipt>();
    public DbSet<ResearchWorkerDelivery> ResearchWorkerDeliveries => Set<ResearchWorkerDelivery>();
    public DbSet<ResearchExecutionEvent> ResearchExecutionEvents => Set<ResearchExecutionEvent>();

    public DbSet<ResearchEnvironmentIdentity> ResearchEnvironmentIdentities => Set<ResearchEnvironmentIdentity>();
    public DbSet<ResearchEnvironmentPreflight> ResearchEnvironmentPreflights => Set<ResearchEnvironmentPreflight>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new ResearchEnvironmentIdentityConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchEnvironmentPreflightConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchExecutionConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchExecutionWorkerConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchExecutionAttemptConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchWorkerClaimReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchWorkerRenewalReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchExecutionEventConfiguration());
        modelBuilder.ApplyConfiguration(new ResearchWorkerDeliveryConfiguration());
        // M03 - Research Studio persistence.
modelBuilder.ApplyConfiguration(
    new ResearchProjectConfiguration());

modelBuilder.ApplyConfiguration(
    new SourceArchiveConfiguration());

modelBuilder.ApplyConfiguration(
    new WorkspaceRevisionConfiguration());

modelBuilder.ApplyConfiguration(
    new RunConfigurationConfiguration());

modelBuilder.ApplyConfiguration(
    new DatasetAttachmentConfiguration());
        modelBuilder.ApplyConfiguration(new EquityOrderReservationConfiguration());

        modelBuilder.Entity<Utilisateur>(entity =>
        {
            entity.ToTable("utilisateurs", table => table.HasCheckConstraint(
                "ck_utilisateurs_status", "status IN ('Active', 'Suspended')"));
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Id).HasColumnName("id");
            entity.Property(user => user.KeycloakSubject)
                .HasColumnName("keycloak_subject")
                .HasMaxLength(255)
                .IsRequired();
            entity.HasIndex(user => user.KeycloakSubject).IsUnique();
            entity.Property(user => user.Username)
                .HasColumnName("username")
                .HasMaxLength(150)
                .IsRequired();
            entity.Property(user => user.Email)
                .HasColumnName("email")
                .HasMaxLength(320);
            entity.Property(user => user.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone")
                .IsRequired();
            entity.Property(user => user.DisplayName)
                .HasColumnName("display_name").HasMaxLength(150)
                .HasDefaultValue("").IsRequired();
            entity.Property(user => user.Status)
                .HasColumnName("status").HasConversion<string>()
                .HasMaxLength(16).HasDefaultValue(UserStatus.Active).IsRequired();
            entity.Property(user => user.AuthVersion)
                .HasColumnName("auth_version").HasDefaultValue(0L)
                .IsConcurrencyToken();
        });

        modelBuilder.Entity<UserAvatar>(entity =>
        {
            entity.ToTable("user_avatars", table => table.HasCheckConstraint(
                "ck_user_avatars_png_size", "octet_length(png) BETWEEN 1 AND 393216"));
            entity.HasKey(avatar => avatar.UserId);
            entity.Property(avatar => avatar.UserId).HasColumnName("user_id").ValueGeneratedNever();
            entity.Property(avatar => avatar.Png).HasColumnName("png").HasColumnType("bytea").IsRequired();
            entity.HasOne<Utilisateur>().WithOne().HasForeignKey<UserAvatar>(avatar => avatar.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProfilJoueur>(entity =>
        {
            entity.ToTable("profils_joueurs");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasColumnName("id");
            entity.Property(p => p.UtilisateurId).HasColumnName("utilisateur_id");
            entity.Property(p => p.PseudoPublic).HasColumnName("pseudo_public")
                .HasMaxLength(32).IsRequired();
            entity.Property(p => p.CreatedAtUtc).HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.HasIndex(p => p.UtilisateurId).IsUnique();
            entity.HasOne<Utilisateur>().WithOne()
                .HasForeignKey<ProfilJoueur>(p => p.UtilisateurId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CompteTrading>(entity =>
        {
            entity.ToTable("comptes_trading", table =>
                table.HasCheckConstraint("ck_comptes_trading_cash_nonnegative", "cash_balance >= 0"));
            entity.HasKey(a => a.Id);
            entity.Property(a => a.OwnerUserId)
                .HasColumnName("owner_user_id")
                .IsRequired();
            entity.Property(a => a.AccountType)
                .HasColumnName("account_type")
                .HasMaxLength(30)
                .IsRequired();
            entity.Property(a => a.Currency)
                .HasColumnName("currency")
                .HasMaxLength(3)
                .IsRequired();
            entity.Property(a => a.CashBalance)
                .HasColumnName("cash_balance")
                .HasPrecision(20, 4);
            entity.Property(a => a.Version)
                .HasColumnName("version")
                .HasDefaultValue(0L)
                .IsConcurrencyToken();
            entity.Property(a => a.CreatedAtUtc)
                .HasColumnName("created_at_utc");
            entity.HasIndex(a => a.OwnerUserId)
                .IsUnique()
                .HasFilter("account_type = 'Personal'");
            entity.HasOne<Utilisateur>()
                .WithMany()
                .HasForeignKey(a => a.OwnerUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.Portefeuille)
                .WithOne(p => p.CompteTrading)
                .HasForeignKey<Portefeuille>(p => p.CompteTradingId);
            entity.HasMany(a => a.Journal)
                .WithOne(j => j.CompteTrading)
                .HasForeignKey(j => j.CompteTradingId);
        });

        modelBuilder.Entity<Portefeuille>(entity =>
        {
            entity.ToTable("portefeuilles");
            entity.HasKey(p => p.CompteTradingId);
            entity.Property(p => p.CompteTradingId)
                .HasColumnName("compte_trading_id");
            entity.HasMany(p => p.Positions)
                .WithOne(p => p.Portefeuille)
                .HasForeignKey(p => p.CompteTradingId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CashJournalEntry>(entity =>
        {
            entity.ToTable("cash_journal");
            entity.HasKey(j => j.Id);
            entity.Property(j => j.CompteTradingId)
                .HasColumnName("compte_trading_id");
            entity.Property(j => j.Amount)
                .HasColumnName("amount")
                .HasPrecision(20, 4);
            entity.Property(j => j.EventKey)
                .HasColumnName("event_key")
                .HasMaxLength(150)
                .IsRequired();
            entity.Property(j => j.CreatedAtUtc)
                .HasColumnName("created_at_utc");
            entity.HasIndex(j => new { j.CompteTradingId, j.EventKey })
                .IsUnique();
        });

        // QD-050/QD-056: a single long-only stock holding per instrument
        // in each portfolio. The account ID is also the portfolio PK.
        modelBuilder.Entity<PositionAction>(entity =>
        {
            entity.ToTable("positions_action", table =>
            {
                table.HasCheckConstraint(
                    "ck_positions_action_quantity_nonnegative", "quantity >= 0");
                table.HasCheckConstraint(
                    "ck_positions_action_cost_basis_nonnegative", "cost_basis >= 0");
                table.HasCheckConstraint(
                    "ck_positions_action_quantity_basis_consistent",
                    "(quantity = 0 AND cost_basis = 0) OR (quantity > 0 AND cost_basis > 0)");
            });
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasColumnName("id");
            entity.Property(p => p.CompteTradingId)
                .HasColumnName("compte_trading_id");
            entity.Property(p => p.InstrumentId)
                .HasColumnName("instrument_id")
                .HasMaxLength(128)
                .IsRequired();
            entity.Property(p => p.Quantity)
                .HasColumnName("quantity");
            entity.Property(p => p.CostBasis)
                .HasColumnName("cost_basis")
                .HasPrecision(28, 8);
            entity.Property(p => p.RealizedPnl)
                .HasColumnName("realized_pnl")
                .HasPrecision(28, 8);
            entity.Property(p => p.Version)
                .HasColumnName("version")
                .HasDefaultValue(0L)
                .IsConcurrencyToken();
            entity.Ignore(p => p.AverageAcquisitionCost);
            entity.HasIndex(p => new { p.CompteTradingId, p.InstrumentId })
                .IsUnique();
        });
        modelBuilder.Entity<EquityTradeSettlement>(entity =>
        {
            entity.ToTable("equity_trade_settlements", table =>
            {
                table.HasCheckConstraint("ck_equity_settlement_quantity_positive", "quantity > 0");
                table.HasCheckConstraint("ck_equity_settlement_price_positive", "execution_price > 0");
                table.HasCheckConstraint("ck_equity_settlement_different_accounts", "buyer_account_id <> seller_account_id");
                table.HasCheckConstraint("ck_equity_settlement_order_link", "(buy_order_id IS NULL AND sell_order_id IS NULL AND session_id IS NULL) OR (buy_order_id IS NOT NULL AND sell_order_id IS NOT NULL AND session_id IS NOT NULL AND buy_order_id <> sell_order_id)");
            });
            entity.HasKey(e => e.ExecutionId);
            entity.Property(e => e.ExecutionId).HasColumnName("execution_id");
            entity.Property(e => e.BuyerAccountId).HasColumnName("buyer_account_id");
            entity.Property(e => e.SellerAccountId).HasColumnName("seller_account_id");
            entity.Property(e => e.InstrumentId).HasColumnName("instrument_id")
                .HasMaxLength(128).IsRequired();
            entity.Property(e => e.Quantity).HasColumnName("quantity");
            entity.Property(e => e.ExecutionPrice).HasColumnName("execution_price")
                .HasPrecision(20, 4);
            entity.Property(e => e.BuyOrderId).HasColumnName("buy_order_id");
            entity.Property(e => e.SellOrderId).HasColumnName("sell_order_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.HasOne<EquityOrderReservation>().WithMany().HasForeignKey(e => e.BuyOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<EquityOrderReservation>().WithMany().HasForeignKey(e => e.SellOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(e => e.SettledAtUtc).HasColumnName("settled_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.HasOne<CompteTrading>().WithMany()
                .HasForeignKey(e => e.BuyerAccountId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CompteTrading>().WithMany()
                .HasForeignKey(e => e.SellerAccountId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
