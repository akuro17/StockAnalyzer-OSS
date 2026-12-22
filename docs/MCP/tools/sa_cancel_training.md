# `sa_cancel_training`

- **Mode**: Execution (`--enable-execution`)

## Contract & Constraints

Asks a training job (supervised or reinforcement learning) to stop and returns its state: Cancelling while the trainer is being stopped, Cancelled once it is. A job that already ended keeps its final state. A cancelled job leaves no model behind.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `jobId` | `string` | Yes | - | The jobId returned by sa_start_training, sa_start_rl_training, or sa_start_portfolio_rl_training. |

## Example Call

```json
{
  "jobId": "20260101-120000000-abcdef12"
}
```

## Common Errors

- `EXECUTION_BUSY`: Maximum concurrent training/execution jobs already running.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, or malformed `jobId` (expected `yyyyMMdd-HHmmssfff-{8 hex}`).
- `JOB_NOT_FOUND`: No training job exists for the supplied `jobId`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

### Purpose and usage

Asks a training job (supervised or reinforcement learning) to stop and returns its state: Cancelling while the trainer is being stopped, Cancelled once it is. A job that already ended keeps its final state. A cancelled job leaves no model behind.

- `/inputSchema/properties/jobId/description`: The jobId returned by sa_start_training.
