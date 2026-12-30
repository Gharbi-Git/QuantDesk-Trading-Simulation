# ML04 — Unsupervised financial learning

This is a research-only module, not an investment recommendation or a trading system.
Use the existing ML00–ML03 snapshot and virtual environment. All weights and returns
are decimals in code and CSVs. No prior source file is replaced.

## Run from apps/quant-engine
```powershell
python -m pip install -r ml/requirements-ml04.txt
python -m unittest discover -s ml/tests -v
python -m ml.experiments.unsupervised --dataset kaggle
Invoke-Item ml/outputs/ml04/kaggle
code ml/notebooks/04_unsupervised_learning.ipynb
```
Each run saves a unique folder. Notebook uses the same .venv kernel.

## Mathematical methodology
1. Reuse `load_snapshot` (hash verification) and ML03 `training_window` (as-of and
   session lookback). Require at least 126 valid one-session returns, at least three
   distinct selected assets, and `2 <= k < asset count`.
2. Standardize each asset's returns using its sample mean and sample standard
   deviation. For Z (T by N), C = Z.T @ Z / (T-1). Eigenvalues are sorted
   descending. Explained variance ratio = eigenvalue / sum of eigenvalues.
   The scores are Z @ V; loadings = V * sqrt(eigenvalues). Compare the full
   spectrum and reconstructed correlation independently to sklearn PCA. Axes
   have arbitrary signs; tied eigenvalues can rotate within their eigenspace.
3. Treat assets as samples, dates as features for K-means. Use Z.T divided by
   2 sqrt(T-1); Euclidean distance then equals sqrt((1-rho)/2). Fit K-means
   with 20 seeded starts, default k=3, and report a sweep of k=2..N-1,
   inertia and silhouette. These are descriptive diagnostics, not proof of
   generalization. K-means clusters all return dimensions, not a PC1/PC2 plot.
4. Compute the hierarchical tree from the condensed correlation-distance
   matrix, using single linkage by default. Average and complete are optional.
   The flat cut is a descriptive cluster view; HRP uses the full leaf order
   and is unaffected by k alone. Ties and different linkage choices can alter
   the order and the resulting allocation.
5. Standard HRP: quasi-diagonalize by the leaf order; recursively bisect the
   ordered list at its midpoint. For each subcluster, use inverse individual
   variance weights to estimate its variance; allocate inversely to the two
   cluster variances. No expected return forecast or global variance
   minimization is involved. This implementation uses the standard midpoint
   split rather than splitting exactly at the tree's root branches.
6. Standard HRP has no 40% cap. A separately labeled adaptation projects HRP
   weights onto the capped simplex, minimizing squared Euclidean deviation
   from the original allocation. It is not standard HRP or an optimal
   risk-parity solution. Compare with capped equal-weight, GMV, Markowitz
   lambda=10 and positive-excess maximum Sharpe. Unavailable Sharpe is reported.
7. Factor variance attribution: if Sigma=D C D, D=diag(annual volatility),
   variance = sum_j eigenvalue_j * (v_j.T D w)^2. Divide by portfolio variance
   for factor variance shares; these are nonnegative and add to one where
   variance is positive. They are not signed per-asset Euler risk shares.

## Experiments
```powershell
python -m ml.experiments.unsupervised --dataset kaggle --clusters 4
python -m ml.experiments.unsupervised --dataset kaggle --linkage average
python -m ml.experiments.unsupervised --dataset kaggle --as-of 2012-12-31 --lookback 504
python -m ml.experiments.unsupervised --dataset kaggle --symbols SPY,QQQ,GLD,TLT --clusters 2
python -m ml.experiments.unsupervised --dataset kaggle --cap 0.25
```
The default k=3, cap=.40, assumed annual rf=.03, seed=42, linkage=single.
An infeasible cap or invalid number of clusters is rejected. Constant returns
and collapsed requested K-means groups are rejected rather than fabricated.

## Reports
`summary.json`, PCA eigenvalue/variance, eigenvectors, loadings and scores CSVs,
cluster membership, silhouette and inertia diagnostics, linkage, correlation
distance, covariance, correlation, strategy comparison, weights, asset risk
shares and PCA factor risk shares. `figures/` contains nine PNGs. All report
calculations use the same estimation sample; no backtest is produced.

## Acceptance
- Full suite: 74 tests including 17 new ML04 tests.
- Historical default: 2733 daily returns, 8 assets; PCA ratio sum 1, 5 PCs
  explain at least 90%. Standard HRP may exceed cap, projected HRP must not.
- At 2012-12-31 with lookback 504, use 502 valid returns only.
- Changing future observations cannot change cutoff results.
- Changing k alone changes flat clustering but not HRP leaf order.
- Report directories must not overwrite prior experiments.

## Scientific limitations
Only 8 selected instruments, no point-in-time constituent or corporate-action
verification, full-sample descriptive results, changing correlations, possible
survivorship bias, no transaction costs or execution simulation. PCA factors
are statistical and cannot be identified as causal economic drivers without
additional evidence. HRP need not outperform classical approaches. Neither
PCA nor clustering predicts future returns. ML05 will introduce supervised
prediction with temporal splits; subsequent walk-forward evaluation is
required to compare strategies.
