using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;
using Domain_Layer.Models;

namespace Application_Layer.Commands.CategoryCommands.CreateCategory
{
    public class CreateCategoryCommandHandler : IRequestHandler<CreateCategoryCommand, OperationResult<CategoryModel>>
    {
        private readonly ICategoryRepository _categoryRepository;
        private readonly ICatalogAuthorizationService _authorization;

        public CreateCategoryCommandHandler(
            ICategoryRepository categoryRepository,
            ICatalogAuthorizationService authorization)
        {
            _categoryRepository = categoryRepository;
            _authorization = authorization;
        }

        public async Task<OperationResult<CategoryModel>> Handle(CreateCategoryCommand request, CancellationToken cancellationToken)
        {
            _authorization.EnsureCanManageCatalog();
            var category = new CategoryModel { Name = request.CategoryName };
            return await _categoryRepository.AddCategoryAsync(category);
        }
    }
}
