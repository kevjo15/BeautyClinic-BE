using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure_Layer.Repositories.Service
{
    public class ServiceRepository : IServiceRepository
    {
        private readonly ElsaBeautyDbContext _context;
        private readonly IBusinessScopeAccessor _scopeAccessor;

        public ServiceRepository(
            ElsaBeautyDbContext context,
            IBusinessScopeAccessor scopeAccessor)
        {
            _context = context;
            _scopeAccessor = scopeAccessor;
        }

        public async Task<IEnumerable<ServiceModel>> GetAllServicesAsync()
        {
            var scope = _scopeAccessor.Current;
            return await ScopedServices(scope).ToListAsync();
        }

        public async Task<ServiceModel?> GetServiceByIdAsync(Guid serviceId)
        {
            var scope = _scopeAccessor.Current;
            return await ScopedServices(scope)
                .SingleOrDefaultAsync(service => service.Id == serviceId);
        }

        public async Task<OperationResult<ServiceModel>> AddServiceAsync(ServiceModel service)
        {
            var scope = _scopeAccessor.Current;
            var categoryValidation = await ValidateCategoryAsync(service.CategoryId, scope);
            if (!categoryValidation.Successful)
            {
                return OperationResult<ServiceModel>.Failure(
                    categoryValidation.Error ?? "Category not found.",
                    categoryValidation.FailureType ?? OperationFailureType.NotFound);
            }

            service.TenantId = scope.TenantId;
            service.OrganizationId = scope.OrganizationId;
            _context.Services.Add(service);
            await _context.SaveChangesAsync();
            return OperationResult<ServiceModel>.Success(service);
        }

        public async Task<OperationResult<ServiceModel>> UpdateServiceAsync(ServiceModel service)
        {
            var scope = _scopeAccessor.Current;
            var existingService = await ScopedServices(scope)
                .SingleOrDefaultAsync(existing => existing.Id == service.Id);
            if (existingService == null)
            {
                return OperationResult<ServiceModel>.Failure(
                    "Service not found.",
                    OperationFailureType.NotFound);
            }

            var categoryValidation = await ValidateCategoryAsync(service.CategoryId, scope);
            if (!categoryValidation.Successful)
            {
                return OperationResult<ServiceModel>.Failure(
                    categoryValidation.Error ?? "Category not found.",
                    categoryValidation.FailureType ?? OperationFailureType.NotFound);
            }

            existingService.Name = service.Name;
            existingService.Description = service.Description;
            existingService.Duration = service.Duration;
            existingService.Price = service.Price;
            existingService.ImageUrl = service.ImageUrl;
            existingService.CategoryId = service.CategoryId;
            await _context.SaveChangesAsync();
            return OperationResult<ServiceModel>.Success(existingService);
        }

        public async Task<OperationResult> DeleteServiceAsync(Guid id)
        {
            var scope = _scopeAccessor.Current;
            var service = await ScopedServices(scope)
                .SingleOrDefaultAsync(existing => existing.Id == id);
            if (service == null)
            {
                return OperationResult.Failure("Service not found.", OperationFailureType.NotFound);
            }

            // Bokningar (även avbokade/historiska) refererar behandlingen.
            // Explicit kontroll — databasen saknade historiskt FK:n på ServiceId,
            // så vi kan inte förlita oss enbart på constraint-felet nedan.
            var hasBookings = await _context.Bookings.AnyAsync(b => b.ServiceId == id);
            if (hasBookings)
            {
                return OperationResult.Failure(
                    "Behandlingen kan inte tas bort eftersom den har bokningar.",
                    OperationFailureType.Conflict);
            }

            _context.Services.Remove(service);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Skyddsnät om en bokning skapas mellan kontrollen och raderingen
                // (FK:n återinförs av migrationen AddBookingServiceForeignKey).
                _context.Entry(service).State = EntityState.Unchanged;
                return OperationResult.Failure(
                    "Behandlingen kan inte tas bort eftersom den har bokningar.",
                    OperationFailureType.Conflict);
            }

            return OperationResult.Success();
        }

        public async Task<IEnumerable<ServiceModel>> GetServicesByCategoryAsync(Guid categoryId)
        {
            var scope = _scopeAccessor.Current;
            var categoryExists = await _context.Categories.AnyAsync(category =>
                category.Id == categoryId &&
                category.TenantId == scope.TenantId &&
                category.OrganizationId == scope.OrganizationId);
            if (!categoryExists)
            {
                return [];
            }

            return await ScopedServices(scope)
                .Where(service => service.CategoryId == categoryId)
                .ToListAsync();
        }

        public async Task<IReadOnlyList<ServiceModel>> GetAllAsync(CancellationToken ct)
        {
            var scope = _scopeAccessor.Current;
            return await ScopedServices(scope).AsNoTracking().ToListAsync(ct);
        }

        public async Task<ServiceModel?> GetByIdAsync(Guid id, CancellationToken ct)
        {
            var scope = _scopeAccessor.Current;
            return await ScopedServices(scope)
                .FirstOrDefaultAsync(service => service.Id == id, ct);
        }

        public async Task UpdateAsync(ServiceModel service, CancellationToken ct)
        {
            var result = await UpdateServiceAsync(service);
            if (!result.Successful)
            {
                throw new KeyNotFoundException(result.Error);
            }
        }

        private IQueryable<ServiceModel> ScopedServices(ResolvedBusinessScope scope)
        {
            return _context.Services.Where(service =>
                service.TenantId == scope.TenantId &&
                service.OrganizationId == scope.OrganizationId);
        }

        private async Task<OperationResult> ValidateCategoryAsync(
            Guid? categoryId,
            ResolvedBusinessScope scope)
        {
            if (!categoryId.HasValue)
            {
                return OperationResult.Success();
            }

            var categoryExists = await _context.Categories.AnyAsync(category =>
                category.Id == categoryId.Value &&
                category.TenantId == scope.TenantId &&
                category.OrganizationId == scope.OrganizationId);

            return categoryExists
                ? OperationResult.Success()
                : OperationResult.Failure(
                    "Category not found.",
                    OperationFailureType.NotFound);
        }
    }
}
