using Application_Layer.Interfaces;
using Application_Layer.Common;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace Infrastructure_Layer.Repositories
{
    public class BookingRepository : IBookingRepository
    {
        private readonly ElsaBeautyDbContext _context;
        private readonly IBusinessScopeAccessor _scopeAccessor;

        public BookingRepository(
            ElsaBeautyDbContext context,
            IBusinessScopeAccessor scopeAccessor)
        {
            _context = context;
            _scopeAccessor = scopeAccessor;
        }

        public async Task<BookingModel?> GetByIdAsync(Guid id)
        {
            var booking = await ScopedBookings()
                .AsNoTracking()
                .Include(b => b.Service)
                .FirstOrDefaultAsync(b => b.Id == id && b.Status != BookingStatus.Cancelled && b.Status != BookingStatus.NoShow);

            if (booking != null)
            {
                await PopulateUsersAsync(new[] { booking });
            }

            return booking;
        }

        public async Task<BookingModel?> GetByIdForReceptionAsync(Guid id)
        {
            var booking = await ScopedBookings()
                .Include(b => b.Service)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (booking != null)
            {
                await PopulateUsersAsync(new[] { booking });
            }

            return booking;
        }

        public async Task AddAsync(BookingModel booking)
        {
            AssignScope(booking);
            await _context.Bookings.AddAsync(booking);
            await _context.SaveChangesAsync();
        }

        public async Task<bool> HasConflictAsync(Guid excludeBookingId, string employeeId, DateTime start, DateTime end)
        {
            return await OrganizationBookings().AnyAsync(b =>
                b.Id != excludeBookingId &&
                b.Status != BookingStatus.Cancelled &&
                b.Status != BookingStatus.NoShow &&
                b.EmployeeId == employeeId &&
                b.StartTime < end && b.EndTime > start);
        }

        public async Task<bool> ExistsByPaymentIntentIdAsync(string paymentIntentId)
        {
            // Oavsett status: även en avbokad/återbetald bokning "förbrukar" sin betalning.
            return await ScopedBookings().AnyAsync(b => b.StripePaymentIntentId == paymentIntentId);
        }

        public Task<BookingModel?> GetByPaymentIntentIdAsync(string paymentIntentId)
        {
            // Oavsett status för idempotens. Scopefiltret förhindrar att ett känt
            // PaymentIntent-id används för att läsa en annan tenant/organisation/plats.
            return ScopedBookings()
                .Include(b => b.Service)
                .FirstOrDefaultAsync(b => b.StripePaymentIntentId == paymentIntentId);
        }

        public async Task<bool> TryAddIfNoConflictAsync(BookingModel booking)
        {
            AssignScope(booking);

            var ownsTransaction = _context.Database.CurrentTransaction == null;
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;

            try
            {
                if (ownsTransaction)
                {
                    transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                }

                var conflict = await OrganizationBookings().AnyAsync(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.NoShow &&
                    b.EmployeeId == booking.EmployeeId &&
                    b.StartTime < booking.EndTime && b.EndTime > booking.StartTime);

                if (conflict)
                {
                    if (transaction != null)
                    {
                        await transaction.RollbackAsync();
                    }
                    return false;
                }

                await _context.Bookings.AddAsync(booking);
                await _context.SaveChangesAsync();
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
                return true;
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 1205)
            {
                // Deadlock - another transaction won, treat as conflict
                return false;
            }
            finally
            {
                if (transaction != null)
                {
                    await transaction.DisposeAsync();
                }
            }
        }

        public async Task UpdateAsync(BookingModel booking)
        {
            EnsureCurrentScope(booking);
            // A handler may create then mutate a booking in one scope. Merge
            // the fresh snapshot into its tracked instance instead of attaching
            // a second entity with the same key.
            var entry = _context.ChangeTracker.Entries<BookingModel>().FirstOrDefault(item => item.Entity.Id == booking.Id);
            if (entry is not null && !ReferenceEquals(entry.Entity, booking))
                entry.CurrentValues.SetValues(booking);
            else entry = _context.Entry(booking);
            entry.State = EntityState.Modified;
            entry.Property(item => item.TenantId).IsModified = false;
            entry.Property(item => item.OrganizationId).IsModified = false;
            entry.Property(item => item.LocationId).IsModified = false;
            await _context.SaveChangesAsync();
        }

        public Task<List<BookingModel>> GetByUserIdAsync(string userId) => GetOwnedAsync(userId, false);
        public Task<List<BookingModel>> GetOwnedAcrossLocationsAsync(string userId) => GetOwnedAsync(userId, true);

        public async Task<BookingModel?> GetOwnedByIdAcrossLocationsAsync(Guid id, string userId)
        {
            var scope = _scopeAccessor.Current;
            var booking = await OrganizationBookings().AsNoTracking().Include(item => item.Service)
                .FirstOrDefaultAsync(item => item.Id == id && item.Status != BookingStatus.Cancelled &&
                    (item.UserId == userId || (item.CustomerRecordId != null &&
                        _context.CustomerRecords.Any(customer => customer.Id == item.CustomerRecordId &&
                            customer.LinkedUserId == userId && !customer.IsArchived &&
                            customer.TenantId == scope.TenantId && customer.OrganizationId == scope.OrganizationId))));
            if (booking is not null) await PopulateUsersAsync([booking]);
            return booking;
        }

        public Task<BookingModel?> GetByIdInOrganizationAsync(Guid id) =>
            OrganizationBookings().AsNoTracking().FirstOrDefaultAsync(item => item.Id == id);

        public Task<BookingModel?> GetByPaymentIntentInOrganizationAsync(string paymentIntentId) =>
            OrganizationBookings().Include(item => item.Service)
                .FirstOrDefaultAsync(item => item.StripePaymentIntentId == paymentIntentId);

        private async Task<List<BookingModel>> GetOwnedAsync(string userId, bool acrossLocations)
        {
            // Alla icke-avbokade visas. Uteblivna MÅSTE synas för kunden — de har
            // debiterats en no-show-avgift och behöver se bokningen det gäller.
            // Avbokade döljs fortsatt (medvetet, som tidigare beteende).
            // ADR 0022: efter en uttrycklig kontokoppling äger samma person också
            // sina gäst- och receptionsbokningar. Kopplingen är den enda vägen dit
            // — ett CustomerRecordId i sig ger ingen åtkomst.
            var scope = _scopeAccessor.Current;
            var source = acrossLocations ? OrganizationBookings() : ScopedBookings();
            var bookings = await source
                .Include(b => b.Service)
                .Where(b => (b.UserId == userId ||
                        (b.CustomerRecordId != null &&
                            _context.CustomerRecords.Any(customer =>
                                customer.Id == b.CustomerRecordId &&
                                customer.LinkedUserId == userId &&
                                customer.TenantId == scope.TenantId &&
                                customer.OrganizationId == scope.OrganizationId &&
                                !customer.IsArchived))) &&
                    b.Status != BookingStatus.Cancelled)
                .ToListAsync();

            await PopulateUsersAsync(bookings);
            return bookings;
        }

        public async Task<List<BookingModel>> GetByDateRangeAsync(DateTime start, DateTime end, bool includeCancelled = false)
        {
            var query = ScopedBookings()
                .Include(b => b.Service)
                .Where(b => (b.StartTime >= start && b.StartTime < end) ||
                           (b.EndTime > start && b.EndTime <= end) ||
                           (b.StartTime <= start && b.EndTime >= end));

            if (!includeCancelled)
            {
                query = query.Where(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.NoShow);
            }

            var bookings = await query.ToListAsync();

            await PopulateUsersAsync(bookings);
            return bookings;
        }

        public async Task<List<BookingModel>> GetDueForReminderAsync(DateTime windowStart, DateTime windowEnd)
        {
            return await ScopedBookings()
                .Include(b => b.Service)
                .Where(b => b.Status == BookingStatus.Active &&
                            b.UserId != null &&
                            b.ReminderSentAt == null &&
                            b.StartTime > windowStart &&
                            b.StartTime <= windowEnd)
                .ToListAsync();
        }

        public async Task<bool> MarkReminderSentAsync(Guid bookingId, DateTime reminderSentAt, DateTime expectedStart)
        {
            var committed = false;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                var claimed = await ScopedBookings().Where(booking => booking.Id == bookingId &&
                        booking.StartTime == expectedStart && booking.Status == BookingStatus.Active && booking.ReminderSentAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(booking => booking.ReminderSentAt, reminderSentAt));
                if (claimed != 1) return false;
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                committed = true;
                return true;
            }
            finally
            {
                // A losing/failed claim must not leak staged rows into the next
                // booking's SaveChanges in the same worker scope.
                if (!committed)
                    foreach (var entry in _context.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added &&
                        (entry.Entity is NotificationModel notification && notification.BookingId == bookingId && notification.Type == NotificationType.BookingReminder ||
                         entry.Entity is Domain_Layer.Models.SaaS.NotificationOutboxModel row && row.BookingId == bookingId && row.Kind == OutboxMessageKind.BookingReminder)).ToList())
                        entry.State = EntityState.Detached;
            }
        }

        public async Task<List<BookingModel>> GetByEmployeeAndRangeAsync(string employeeId, DateTime from, DateTime to)
        {
            var bookings = await ScopedBookings()
                .Include(b => b.Service)
                .Where(b => b.EmployeeId == employeeId &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.NoShow &&
                    ((b.StartTime >= from && b.StartTime < to) ||
                     (b.EndTime > from && b.EndTime <= to) ||
                     (b.StartTime <= from && b.EndTime >= to)))
                .ToListAsync();

            await PopulateUsersAsync(bookings);
            return bookings;
        }

        public async Task<List<BookingModel>> GetAllAsync()
        {
            var bookings = await ScopedBookings()
                .Include(b => b.Service)
                .Where(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.NoShow)
                .ToListAsync();

            await PopulateUsersAsync(bookings);
            return bookings;
        }

        private async Task PopulateUsersAsync(IEnumerable<BookingModel> bookings)
        {
            var bookingList = bookings.ToList();
            var locationIds = bookingList.Select(item => item.LocationId).Distinct().ToArray();
            var locations = await _context.Locations.AsNoTracking()
                .Where(item => locationIds.Contains(item.Id) &&
                    item.TenantId == _scopeAccessor.Current.TenantId &&
                    item.OrganizationId == _scopeAccessor.Current.OrganizationId)
                .ToDictionaryAsync(item => item.Id);
            foreach (var item in bookingList)
                if (locations.TryGetValue(item.LocationId, out var location))
                { item.LocationName = location.Name; item.LocationSlug = location.Slug; }
            var ids = bookingList
                .SelectMany(booking => new[] { booking.UserId, booking.EmployeeId })
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct()
                .ToList();

            if (ids.Count > 0)
            {
                var users = await _context.Users
                    .Where(user => ids.Contains(user.Id))
                    .ToDictionaryAsync(user => user.Id, MapToDomainUser);

                foreach (var booking in bookingList)
                {
                    if (booking.UserId is not null &&
                        users.TryGetValue(booking.UserId, out var user))
                    {
                        booking.User = user;
                    }

                    if (!string.IsNullOrWhiteSpace(booking.EmployeeId) &&
                        users.TryGetValue(booking.EmployeeId, out var employee))
                    {
                        booking.Employee = employee;
                    }
                }
            }

            var customerRecordIds = bookingList
                .Where(booking => booking.CustomerRecordId.HasValue)
                .Select(booking => booking.CustomerRecordId!.Value)
                .Distinct()
                .ToList();
            if (customerRecordIds.Count == 0)
            {
                return;
            }

            var scope = _scopeAccessor.Current;
            var customerRecords = await _context.CustomerRecords
                .Where(customer =>
                    customer.TenantId == scope.TenantId &&
                    customer.OrganizationId == scope.OrganizationId &&
                    customerRecordIds.Contains(customer.Id))
                .ToDictionaryAsync(customer => customer.Id);
            foreach (var booking in bookingList)
            {
                if (booking.CustomerRecordId.HasValue &&
                    customerRecords.TryGetValue(booking.CustomerRecordId.Value, out var customer))
                {
                    booking.CustomerRecord = customer;
                }
            }
        }

        private static UserModel MapToDomainUser(ApplicationUser user)
        {
            return new UserModel
            {
                Id = user.Id,
                UserName = user.UserName,
                Email = user.Email,
                PhoneNumber = user.PhoneNumber,
                FirstName = user.FirstName,
                LastName = user.LastName,
                IsDeleted = user.IsDeleted
            };
        }

        public async Task<List<BookingModel>> GetUpcomingGuestBookingsByNormalizedEmailAsync(
            string normalizedEmail,
            DateTime nowUtc)
        {
            var scope = _scopeAccessor.Current;

            // Bara gästbokningar: en kund med konto ser sina tider i appen och
            // ska inte få en länk som kringgår inloggningen. Bara kommande:
            // länken skickas om för att kunna ändra en tid, inte för att bläddra
            // i historik. Avbokade utesluts — det finns inget att hantera.
            return await OrganizationBookings()
                .Include(booking => booking.Service)
                .Where(booking =>
                    booking.UserId == null &&
                    booking.CustomerRecordId != null &&
                    booking.Status == BookingStatus.Active &&
                    booking.EndTime > nowUtc &&
                    _context.CustomerRecords.Any(customer =>
                        customer.Id == booking.CustomerRecordId &&
                        customer.NormalizedEmail == normalizedEmail &&
                        !customer.IsArchived &&
                        customer.TenantId == scope.TenantId &&
                        customer.OrganizationId == scope.OrganizationId))
                .OrderBy(booking => booking.StartTime)
                .ToListAsync();
        }

        private IQueryable<BookingModel> OrganizationBookings()
        {
            var scope = _scopeAccessor.Current;
            return _context.Bookings.Where(booking => booking.TenantId == scope.TenantId &&
                booking.OrganizationId == scope.OrganizationId);
        }

        private IQueryable<BookingModel> ScopedBookings()
        {
            var scope = _scopeAccessor.Current;
            return _context.Bookings.Where(booking =>
                booking.TenantId == scope.TenantId &&
                booking.OrganizationId == scope.OrganizationId &&
                booking.LocationId == scope.LocationId);
        }

        private void AssignScope(BookingModel booking)
        {
            var scope = _scopeAccessor.Current;
            booking.TenantId = scope.TenantId;
            booking.OrganizationId = scope.OrganizationId;
            booking.LocationId = scope.LocationId;
        }

        private void EnsureCurrentScope(BookingModel booking)
        {
            var scope = _scopeAccessor.Current;
            if (booking.TenantId != scope.TenantId ||
                booking.OrganizationId != scope.OrganizationId ||
                booking.LocationId != scope.LocationId)
            {
                throw new KeyNotFoundException($"Booking with ID {booking.Id} was not found.");
            }
        }
    }
}
