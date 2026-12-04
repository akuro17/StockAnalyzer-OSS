# 05. AI Prediction & Machine Learning Settings

This document covers all user configuration files governing AI trend predictions, Python IPC integration, ensemble prediction models, training resource limits, and reinforcement learning storage retention.

---

## 1. AI Prediction Settings (`user_prediction_settings.json`)

| Attribute | Detail |
|---|---|
| **File Location** | `Data/Config/user_prediction_settings.json` |
| **Path Resolver** | `PathDiscovery.ResolveConfigPath("user_prediction_settings.json")` |
| **Managing Class** | `StockAnalyzer.Avalonia.Services.PredictionSettingsManager` |

Stores user overrides for runtime inference window size.

```json
{
  "WindowSize": 60
}
```

- **`WindowSize`** (`integer`, default `60`): Number of sequential bars fed into the ONNX prediction input tensor.

---

## 2. Python Environment Settings (`user_python_settings.json`)

| Attribute | Detail |
|---|---|
| **File Location** | `Data/Config/user_python_settings.json` |
| **Path Resolver** | `PathDiscovery.ResolveConfigPath("user_python_settings.json")` |
| **Managing Class** | `StockAnalyzer.Avalonia.Services.PythonSettingsManager` |

```json
{
  "ShowUpdateConfirmationDialog": true
}
```

- **`ShowUpdateConfirmationDialog`** (`boolean`, default `true`): When `false`, suppresses prompt dialogs when newer package versions are detected, skipping manual confirmations.

---

## 3. Ensemble Prediction Model (`user_ensemble_settings.json`)

| Attribute | Detail |
|---|---|
| **File Location** | `Data/Config/user_ensemble_settings.json` |
| **Path Resolver** | `PathDiscovery.ResolveConfigPath("user_ensemble_settings.json")` |
| **Managing Class** | `StockAnalyzer.Core.Services.EnsembleSettingsManager` (`IEnsembleSettingsManager`) |
| **Model Class** | `StockAnalyzer.Core.Services.EnsembleSpec` |

Defines an ensemble of multiple trained ONNX model generations combining their class probability distributions into a weighted consensus prediction.

### Invariants & Validation Constraints
- **Member Count**: Between 1 and 10 members (`MaximumMembers = 10`).
- **Distinct Models**: `ModelId` strings must be unique within the members list and refer to an actual trained model generation under `Data/Models/`.
- **Weights**: Each `Weight` must be a finite floating-point number $\ge 0.0$.
- **Sum of Weights**: Weights must sum to $1.0$ within a floating-point tolerance of $1 \times 10^{-4}$ ($| \sum w_i - 1.0 | \le 0.0001$).
- **Strict Model Compatibility**: All model generations in an ensemble must share identical target classification contracts (verified via ONNX model metadata):
  - **`Timeframe`**: Must be identical across all members (e.g. all `"D1"`).
  - **`Horizon`**: Must be identical prediction step count (e.g. all `5`).
  - **`Labels`**: Set of output class labels must match (e.g. `["Down", "Neutral", "Up"]`).
  - **`NeutralThreshold`**: Price change percentage boundary for Neutral classification must match.
  - **`PriceAdjustment`**: Adjusted vs unadjusted price baseline contract must match.
  *(Note: Model architecture, window size, and hidden layer dimensions can vary between members; each member preprocesses its input tensor according to its own specification before the ensemble combines their posterior probability vectors).*

### Reference Example
```json
{
  "Members": [
    {
      "ModelId": "gen_20261015_lstm_d1",
      "Weight": 0.6
    },
    {
      "ModelId": "gen_20261020_transformer_d1",
      "Weight": 0.4
    }
  ]
}
```

---

## 4. Training Wizard Resource Limits (`user_training_resource_settings.json`)

| Attribute | Detail |
|---|---|
| **File Location** | `Data/Config/user_training_resource_settings.json` |
| **Path Resolver** | `PathDiscovery.ResolveConfigPath("user_training_resource_settings.json")` |
| **Managing Class** | `StockAnalyzer.Core.Services.TrainingResourceSettings` (`ITrainingResourceSettings`) |
| **Schema Version** | `1` (`schema_version = 1` required) |

Optional limits for training runs (Settings > Training Wizard). A limit that is absent or `null` is not set by this file: the matching environment variable is used, and without it the default. The MCP server reads this file only with `--enable-execution`, once at start-up, and never writes it; restart the server after a change. Reinforcement learning applies only values below 10000 samples and 256 MiB.

### Schema Specification

| Property | Type | Range | When not set | Description |
|---|---|---|---|---|
| `schema_version` | `integer` | `1` | required | Schema version identifier; another value makes the load fail. |
| `max_channels` | `integer` or `null` | `1`..`1024` | `SA_MAX_COMPOSED_CHANNELS`, else `1024` | Most expanded input feature channels. |
| `max_tensor_size_mib` | `integer` or `null` | `1`..`1048576` | `SA_MAX_COMPOSED_TENSOR_SIZE_MB`, else `256`, or less when the active performance profile gives a smaller memory budget; a supervised run with more than `10000` samples gets what they need | Most memory of one input window and of the training population, in MiB. |
| `max_samples` | `integer` or `null` | `1`..`1048576` | `SA_MAX_COMPOSED_BATCH_SAMPLES`, else the automatic value: `10000`, or up to `40000` for supervised training of a measured shape | Most samples of a training dataset. A value above what the machine can hold is lowered when a run starts. |

A value outside its range makes the whole file fail to load. An older version of the application cannot load values above `256` MiB or `10000` samples and then refuses to start training.

### Reference Example
```json
{
  "schema_version": 1,
  "max_channels": 64,
  "max_tensor_size_mib": 128,
  "max_samples": 5000
}
```

---

## 5. Reinforcement Learning Storage Policy (`user_rl_artifact_settings.json`)

| Attribute | Detail |
|---|---|
| **File Location** | `Data/Config/user_rl_artifact_settings.json` |
| **Path Resolver** | `PathDiscovery.ResolveConfigPath("user_rl_artifact_settings.json")` |
| **Managing Class** | `StockAnalyzer.Core.Services.ReinforcementLearning.RlArtifactSettings` |
| **Model Class** | `StockAnalyzer.Core.Services.ReinforcementLearning.RlArtifactPolicy` |
| **Schema Version** | `1` |

Defines disk quota and retention rules for checkpoints and policy weights generated during reinforcement learning training runs.

### Schema Specification

| Property | Type | Default | Description |
|---|---|---|---|
| `SchemaVersion` | `integer` | `1` | Format schema version. |
| `Policy.QuotaGiB` | `decimal` | `10.0` | Maximum disk space in GiB dedicated to RL artifacts under `Data/TrainingArtifacts/`. |
| `Policy.MinimumFreeGiB` | `decimal` | `5.0` | Minimum free disk space required on host drive before training starts. |
| `Policy.FailedRetentionDays` | `integer` | `7` | Retention period in days for aborted or crashed training run checkpoints. |
| `Policy.NonactiveRetentionDays` | `integer?` | `30` | Retention days for superseded model generations. |
| `Policy.NonactiveKeepCount` | `integer?` | `5` | Minimum count of historical generations retained regardless of age. |
| `Policy.CheckpointKeepCount` | `integer` | `3` | Maximum rolling checkpoints saved per active training session. |

### Reference Example
```json
{
  "SchemaVersion": 1,
  "Policy": {
    "QuotaGiB": 10.0,
    "MinimumFreeGiB": 5.0,
    "FailedRetentionDays": 7,
    "NonactiveRetentionDays": 30,
    "NonactiveKeepCount": 5,
    "CheckpointKeepCount": 3
  }
}
```
