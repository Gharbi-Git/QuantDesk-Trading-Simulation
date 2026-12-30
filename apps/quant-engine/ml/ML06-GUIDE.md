# ML06 — Explainable volatility forecasting
ML06 uses the ML05 validation winner, retrains it on exactly the matured pre-test labels, and explains the held-out forecasts. It does not choose a model using test scores. If a persistence baseline wins, explain that baseline rather than forcing an ML winner.
The explained function is f(x)=exp(model.predict(x)) for ML models, or the persistence forecast itself for a baseline. This is annualized volatility in decimal units, NOT log volatility. Multiply contributions by 100 for percentage points.
For a fixed background B of complete origins drawn evenly from matured pre-test training rows, v(S)=mean_{b in B} f(x_S,b_{not S}). Exact Shapley enumeration over 2^8=256 coalitions per explained row yields phi_i. The sum plus the reference mean must reconstruct the prediction. The first row is independently checked against SHAP ExactExplainer with the identical background and output function.
The default explanation sample is five evenly spaced held-out origins (all assets); reference uses eight evenly spaced training origins (all assets). These sample sizes are computational research settings, not proven optimal. Global importance is mean absolute SHAP across only the explained sample. Masking correlated features can construct implausible combinations. SHAP describes the model, not causes or the reliability of a forecast.
## Commands
From apps/quant-engine, active .venv:
- `python -m pip install -r ml/requirements-ml06.txt`
- `python -m unittest discover -s ml/tests -v`
- `python -m ml.experiments.explain --dataset kaggle`
- `Invoke-Item ml/outputs/ml06/kaggle`
Optional `--explain-dates 10` for a larger explained sample; `--background-dates 16` changes the reference and therefore the attribution game. Every run writes a separate folder.
The current module is research only, not a live prediction endpoint. It does not modify portfolio weights or persist model artifacts.
