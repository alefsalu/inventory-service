using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Commands;
using Inventory.Application.Contracts;
using Inventory.Application.Queries;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Inventory.Api.Controllers;

[ApiController]
[Route("api/v1/reservations")]
[Produces("application/json")]
public sealed class ReservationsController : ControllerBase
{
    private readonly CreateReservationHandler _createReservationHandler;
    private readonly GetReservationByIdHandler _getReservationByIdHandler;
    private readonly ConfirmReservationHandler _confirmReservationHandler;
    private readonly ReleaseReservationHandler _releaseReservationHandler;

    public ReservationsController(
        CreateReservationHandler createReservationHandler,
        GetReservationByIdHandler getReservationByIdHandler,
        ConfirmReservationHandler confirmReservationHandler,
        ReleaseReservationHandler releaseReservationHandler)
    {
        _createReservationHandler = createReservationHandler;
        _getReservationByIdHandler = getReservationByIdHandler;
        _confirmReservationHandler = confirmReservationHandler;
        _releaseReservationHandler = releaseReservationHandler;
    }

    [HttpPost]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(ReservationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ReservationDto>> Create(
        [FromBody] CreateReservationRequest request,
        CancellationToken ct)
    {
        var command = new CreateReservationCommand(
            request.Sku,
            request.OrderId,
            User.GetUserId(),
            request.Quantity,
            request.TtlSeconds);

        var result = await _createReservationHandler.HandleAsync(command, ct);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(ReservationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationDto>> GetById(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var query = new GetReservationByIdQuery(id, User.GetUserId(), User.IsAdmin());
        var result = await _getReservationByIdHandler.HandleAsync(query, ct);
        return Ok(result);
    }

    [HttpPost("{id:guid}/confirm")]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(ReservationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ReservationDto>> Confirm(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var command = new ConfirmReservationCommand(id, User.GetUserId(), User.IsAdmin());
        var result = await _confirmReservationHandler.HandleAsync(command, ct);
        return Ok(result);
    }

    [HttpPost("{id:guid}/release")]
    [Authorize(Roles = "USER,ADMIN")]
    [ProducesResponseType(typeof(ReservationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ReservationDto>> Release(
        [FromRoute] Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReleaseReservationRequest? request,
        CancellationToken ct)
    {
        var command = new ReleaseReservationCommand(id, User.GetUserId(), User.IsAdmin(), request?.Reason);
        var result = await _releaseReservationHandler.HandleAsync(command, ct);
        return Ok(result);
    }
}
