using MediatR;
using Application_Layer.Commands.CategoryCommands.DeleteCategory;
using Application_Layer.Interfaces;
using Domain_Layer.Common;

public class DeleteCategoryCommandHandler : IRequestHandler<DeleteCategoryCommand, OperationResult>
{
    private readonly ICategoryRepository _categoryRepository;
    private readonly ICatalogAuthorizationService _authorization;

    public DeleteCategoryCommandHandler(
        ICategoryRepository categoryRepository,
        ICatalogAuthorizationService authorization)
    {
        _categoryRepository = categoryRepository;
        _authorization = authorization;
    }

    public async Task<OperationResult> Handle(DeleteCategoryCommand request, CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageCatalog();
        return await _categoryRepository.DeleteCategoryAsync(request.CategoryId);
    }
}
