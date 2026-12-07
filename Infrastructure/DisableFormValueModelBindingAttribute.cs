using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TestProject.Infrastructure {
    /// <summary>
    /// Stops MVC from reading a multipart body into form values before the action runs.
    /// Without this, the framework consumes (and buffers) the whole upload, and the action's own
    /// streaming <c>MultipartReader</c> finds an empty body.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter {
        public void OnResourceExecuting(ResourceExecutingContext context) {
            var factories = context.ValueProviderFactories;
            factories.RemoveType<FormValueProviderFactory>();
            factories.RemoveType<FormFileValueProviderFactory>();
            factories.RemoveType<JQueryFormValueProviderFactory>();
        }

        public void OnResourceExecuted(ResourceExecutedContext context) { }
    }
}
