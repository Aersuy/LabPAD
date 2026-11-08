using http_contracts.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using shared.Logging;

namespace DataWarehouse.Infrastructure
{
    // Turns the two exceptions that cross the HTTP boundary into status codes, so the
    // controllers stay a mapping of requests onto service calls. Anything else is a bug
    // and is left to bubble up as a 500.
    public sealed class BoundaryExceptionFilter : IExceptionFilter
    {
        private readonly FileLogger _logger;

        public BoundaryExceptionFilter(FileLogger logger)
        {
            _logger = logger;
        }

        public void OnException(ExceptionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            switch (context.Exception)
            {
                case InvalidDataException invalid:
                    context.Result = Problem(StatusCodes.Status400BadRequest, "InvalidRequest", invalid.Message);
                    context.ExceptionHandled = true;
                    break;
                case WarehouseStorageException unavailable:
                    _logger.Log("Warehouse", "Error", $"Storage unavailable: {unavailable.InnerException?.Message}");
                    context.Result = Problem(StatusCodes.Status503ServiceUnavailable, "StorageUnavailable", unavailable.Message);
                    context.ExceptionHandled = true;
                    break;
            }
        }

        private static ObjectResult Problem(int statusCode, string error, string detail) =>
            new(new ErrorResource { Error = error, Detail = detail }) { StatusCode = statusCode };
    }
}
