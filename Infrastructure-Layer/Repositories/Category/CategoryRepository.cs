using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

public class CategoryRepository : ICategoryRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public CategoryRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public async Task<IEnumerable<CategoryModel>> GetAllCategoriesAsync()
    {
        var scope = _scopeAccessor.Current;
        return await _context.Categories
            .Where(category =>
                category.TenantId == scope.TenantId &&
                category.OrganizationId == scope.OrganizationId)
            .Include(category => category.Services.Where(service =>
                service.TenantId == scope.TenantId &&
                service.OrganizationId == scope.OrganizationId))
            .ToListAsync();
    }

    public async Task<OperationResult<CategoryModel>> AddCategoryAsync(CategoryModel category)
    {
        var scope = _scopeAccessor.Current;
        category.TenantId = scope.TenantId;
        category.OrganizationId = scope.OrganizationId;
        await _context.Categories.AddAsync(category);
        await _context.SaveChangesAsync();
        return OperationResult<CategoryModel>.Success(category);
    }

    public async Task<OperationResult<CategoryModel>> UpdateCategoryAsync(CategoryModel category)
    {
        var scope = _scopeAccessor.Current;
        var existingCategory = await _context.Categories.SingleOrDefaultAsync(existing =>
            existing.Id == category.Id &&
            existing.TenantId == scope.TenantId &&
            existing.OrganizationId == scope.OrganizationId);
        if (existingCategory == null)
        {
            return OperationResult<CategoryModel>.Failure(
                "Category not found.",
                OperationFailureType.NotFound);
        }

        existingCategory.Name = category.Name;
        _context.Categories.Update(existingCategory);
        await _context.SaveChangesAsync();
        return OperationResult<CategoryModel>.Success(existingCategory);
    }

    public async Task<OperationResult> DeleteCategoryAsync(Guid id)
    {
        var scope = _scopeAccessor.Current;
        var category = await _context.Categories.SingleOrDefaultAsync(existing =>
            existing.Id == id &&
            existing.TenantId == scope.TenantId &&
            existing.OrganizationId == scope.OrganizationId);
        if (category == null)
        {
            return OperationResult.Failure(
                "Category not found.",
                OperationFailureType.NotFound);
        }

        _context.Categories.Remove(category);
        await _context.SaveChangesAsync();
        return OperationResult.Success();
    }

    public async Task<CategoryModel?> GetByIdAsync(Guid id)
    {
        var scope = _scopeAccessor.Current;
        return await _context.Categories.SingleOrDefaultAsync(category =>
            category.Id == id &&
            category.TenantId == scope.TenantId &&
            category.OrganizationId == scope.OrganizationId);
    }
}
