# `sa_start_training`

- **Mode**: Execution (`--enable-execution`)

## Contract & Constraints

Starts one supervised training job (the Training Wizard's path) on stored daily bars and returns at once with a jobId; poll sa_get_training_status until the state is final. The model is written to a temporary folder that is deleted when the server stops: nothing is saved under Data and nothing is registered (copy or export artifacts out before stopping if needed). Fixed by the server: daily bars, OHLCV min-max features, a fresh model, no ensemble. Frameworks, architectures and hyperparameters (names, defaults, ranges) are listed in sa_get_capabilities under execution. Only a limited number of jobs run at once (EXECUTION_BUSY). A server whose temporary folder path is too long for the trainer is refused before anything is created (SANDBOX_PATH_TOO_LONG).

The sample and tensor limits follow the same rules as the Training Wizard, from the saved training limits and the performance profile read once at start-up (never written; restart after a change). Without a saved or environment value the sample limit is 10000, or up to 40000 for a measured shape (at most 5 input channels, window at most 60, LightGBM or lstm, default or smaller model size, no fixed z-score or CPCV). When the limits carry a warning (for example a value that was lowered, or a risk of running out of memory), the first line of the job's messages starts with "Training limits" and names the effective limits and the warnings; without a warning there is no such line. A settings file that cannot be read refuses the job.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | Yes | - | Symbols to train on, 1 to 100, none twice ('.' and '-' are interchangeable). |
| `startDate` | `string` | No | - | First date of the training data (yyyy-MM-dd). Default: the start of the stored data. |
| `endDate` | `string` | No | - | Last date of the training data (yyyy-MM-dd). Default: the end of the stored data. |
| `framework` | `string` | Yes | enum: `["PyTorch","LightGBM","TensorFlow"]` | Training framework. |
| `architecture` | `string` | Yes | - | Architecture of the framework (see sa_get_capabilities, execution.architectures). |
| `windowSize` | `integer` | Yes | - | Input length in bars. |
| `horizon` | `integer` | Yes | - | How many bars ahead the label looks. |
| `targetType` | `string` | No | enum: `["Classification","Regression"]` | Learning objective. Default Classification. |
| `nSplits` | `integer` | No | default: `5` | Number of walk-forward splits. |
| `fixedZScore` | `boolean` | No | - | Standardize features with population Z-score. Default false. |
| `clipSigma` | `number` | No | - | Optional positive outlier clipping multiple after Z-score (for example 3.0). |
| `calibration` | `boolean` | No | - | Fitted temperature probability calibration for classification. Default false. |
| `cpcv` | `boolean` | No | - | Combinatorial purged cross-validation evaluation. Default false. |
| `hyperparameters` | `object` | No | - | Trainer hyperparameters by key (see sa_get_capabilities, execution.hyperparameters); a value is a string or a number. A key left out keeps the trainer's default. |

## Example Call

```json
{
  "symbols": [
    "7203-T"
  ],
  "framework": "LightGbm",
  "architecture": "LightGbmStandard",
  "windowSize": 30,
  "horizon": 5
}
```

## Common Errors

- `EXECUTION_BUSY`: Maximum concurrent training/execution jobs already running.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/nSplits/description`: Number of walk-forward splits.
- `/inputSchema/properties/clipSigma/description`: Optional positive outlier clipping multiple after Z-score (for example 3.0).
