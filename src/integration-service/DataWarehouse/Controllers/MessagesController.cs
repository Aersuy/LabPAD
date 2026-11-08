using DataWarehouse.Mapping;
using DataWarehouse.Services;
using db_service.Interfaces;
using db_service.Models;
using http_contracts.Contracts;
using http_contracts.Mapping;
using Microsoft.AspNetCore.Mvc;

namespace DataWarehouse.Controllers
{
    // Maps the message requests onto the warehouse services.
    // PUT is the write method of the storage nodes, GET the read method of the clients.
    // The response format follows the Accept header, or ?format=json|xml.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    public sealed class MessagesController : ControllerBase
    {
        private readonly MessagePublishService _publisher;
        private readonly IMessageQueryService _queries;

        public MessagesController(MessagePublishService publisher, IMessageQueryService queries)
        {
            _publisher = publisher;
            _queries = queries;
        }

        // The id in the URI makes the write idempotent: resending it reports a duplicate
        // instead of storing the message twice.
        [HttpPut("messages/{messageId}")]
        public async Task<ActionResult<StoreResultResource>> Put(string messageId, [FromBody] MessageResource? message)
        {
            Guid id = MessageResourceMapper.ParseId(messageId, "messageId");
            StoreResultResource result = await _publisher.StoreAsync(MessageResourceMapper.ToEnvelope(message, id));
            if (result.Duplicate)
            {
                return Ok(result);
            }
            return Created($"/messages/{result.MessageId}", result);
        }

        [HttpGet("messages/{messageId}")]
        public async Task<ActionResult<MessageResource>> GetById(string messageId) =>
            await FindAsync(MessageResourceMapper.ParseId(messageId, "messageId"));

        // Singular route with the id in the query string, the shape used by the lab examples.
        [HttpGet("message")]
        public async Task<ActionResult<MessageResource>> GetByQueryId([FromQuery] string? id) =>
            await FindAsync(MessageResourceMapper.ParseId(id, "id"));

        [HttpGet("messages")]
        public async Task<ActionResult<MessagePageResource>> GetPage(
            [FromQuery] string? subject, [FromQuery] int? offset, [FromQuery] int? limit)
        {
            PageRequest page = PageRequest.Create(offset, limit);
            MessagePage result = await _queries.GetMessagePageAsync(ParseSubjects(subject), page.Offset, page.Limit);
            return Ok(new MessagePageResource
            {
                Offset = result.Offset,
                Limit = result.Limit,
                Total = result.Total,
                Items = result.Items.Select(MessageResourceMapper.ToResource).ToList(),
            });
        }

        // Pull based change feed for the source node: the delivery state of its message.
        [HttpGet("messages/{messageId}/deliveries")]
        public async Task<ActionResult<DeliveryStatusListResource>> GetDeliveries(string messageId)
        {
            Guid id = MessageResourceMapper.ParseId(messageId, "messageId");
            IReadOnlyList<DeliveryStatusRow> rows = await _queries.GetDeliveryStatusesAsync(id);
            return Ok(DeliveryStatusMapper.ToResource(id, rows));
        }

        private async Task<ActionResult<MessageResource>> FindAsync(Guid messageId)
        {
            var envelope = await _queries.GetMessageAsync(messageId);
            if (envelope is null)
            {
                return NotFound(new ErrorResource { Error = "NotFound", Detail = $"No message {messageId}" });
            }
            return Ok(MessageResourceMapper.ToResource(envelope));
        }

        private static List<string> ParseSubjects(string? subject) =>
            (subject ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct()
                .ToList();
    }
}
