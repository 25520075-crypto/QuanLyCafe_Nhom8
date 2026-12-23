using System;
using System.Data;

namespace QuanLyCafe_Nhom8.Services
{
    public class MenuProxyService
    {
        public bool UseNetworkClient { get; set; } = true;

        public DataTable GetAllCategories()
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin GET_CATEGORIES_REQ.");
        }

        public DataTable GetProductsForManager(int categoryId, string keyword)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin GET_ALL_PRODUCTS_REQ.");
        }

        public bool AddCategory(string categoryName)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin ADD_CATEGORY_REQ.");
        }

        public bool InsertProduct(int categoryId, string name, decimal price, string imagePath, bool isActive)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin INSERT_PRODUCT_REQ.");
        }

        public bool UpdateProduct(int productId, int categoryId, string name, decimal price, string imagePath, bool isActive)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin UPDATE_PRODUCT_REQ.");
        }

        public bool ToggleProductStatus(int productId, bool isActive)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin TOGGLE_PRODUCT_REQ.");
        }

        public bool DeleteProduct(int productId)
        {
            throw new NotSupportedException("Vui lòng sử dụng NetworkClient với gói tin DELETE_PRODUCT_REQ.");
        }
    }
}
