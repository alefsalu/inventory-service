using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Commands;
using Inventory.Application.Contracts;
using Inventory.Application.Queries;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.Api.Controllers;

[ApiController]
[Route("api/v1/items")]
[Produces("application/json")]
public sealed class ItemsController : ControllerBase
{
    private readonly CreateItemHandler _createItemHandler;
    private readonly RestockItemHandler _restockItemHandler;
    private readonly AdjustStockHandler _adjustStockHandler;
    private readonly GetItemBySkuHandler _getItemBySkuHandler;
    private readonly ListItemsHandler _listItemsHandler;
    private readonly ListMovementsHandler _listMovementsHandler;

    public ItemsController(
        CreateItemHandler createItemHandler,
        RestockItemHandler restockItemHandler,
        AdjustStockHandler adjustStockHandler,
        GetItemBySkuHandler getItemBySkuHandler,
        ListItemsHandler listItemsHandler,
        ListMovementsHandler listMovementsHandler)
    {
        _createItemHandler = createItemHandler;
        _restockItemHandler = restockItemHandler;
        _adjustStockHandler = adjustStockHandler;
        _getItemBySkuHandler = getItemBySkuHandler;
        _listItemsHandler = listItemsHandler;
        _listMovementsHandler = listMovementsHandler;
    }

    [HttpPost]
    [Authorize(Roles = "ADMIN")]
    [ProducesResponseType(typeof(InventoryItemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryItemDto>> Create(
        [FromBody] CreateItemRequest request,
        CancellationToken ct)
    {
        var command = new CreateItemCommand(
            request.Sku,
            request.Name,
            request.InitialQuantity,
            request.ReorderThreshold,
            User.GetActorId());

        var result = await _createItemHandler.HandleAsync(command, ct);
        return CreatedAtAction(nameof(GetBySku), new { sku = result.Sku }, result);
    }

    [HttpGet]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(PagedResult<InventoryItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResult<InventoryItemDto>>> List(
        [FromQuery] int page = 0,
        [FromQuery] int size = 20,
        [FromQuery] string? sku = null,
        CancellationToken ct = default)
    {
        var result = await _listItemsHandler.HandleAsync(new ListItemsQuery(page, size, sku), ct);
        return Ok(result);
    }

    [HttpGet("{sku}")]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(InventoryItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InventoryItemDto>> GetBySku(
        [FromRoute] string sku,
        CancellationToken ct)
    {
        var result = await _getItemBySkuHandler.HandleAsync(new GetItemBySkuQuery(sku), ct);
        return Ok(result);
    }

    [HttpPost("{sku}/restock")]
    [Authorize(Roles = "ADMIN")]
    [ProducesResponseType(typeof(InventoryItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<InventoryItemDto>> Restock(
        [FromRoute] string sku,
        [FromBody] RestockItemRequest request,
        CancellationToken ct)
    {
        var command = new RestockItemCommand(
            sku,
            request.Quantity,
            request.Reason,
            User.GetActorId());

        var result = await _restockItemHandler.HandleAsync(command, ct);
        return Ok(result);
    }

    [HttpPost("{sku}/adjust")]
    [Authorize(Roles = "ADMIN")]
    [ProducesResponseType(typeof(InventoryItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<InventoryItemDto>> Adjust(
        [FromRoute] string sku,
        [FromBody] AdjustStockRequest request,
        CancellationToken ct)
    {
        var command = new AdjustStockCommand(
            sku,
            request.Delta,
            request.Reason,
            User.GetActorId());

        var result = await _adjustStockHandler.HandleAsync(command, ct);
        return Ok(result);
    }

    [HttpGet("{sku}/movements")]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(PagedResult<StockMovementDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<StockMovementDto>>> ListMovements(
        [FromRoute] string sku,
        [FromQuery] int page = 0,
        [FromQuery] int size = 20,
        CancellationToken ct = default)
    {
        var result = await _listMovementsHandler.HandleAsync(new ListMovementsQuery(sku, page, size), ct);
        return Ok(result);
    }
}
