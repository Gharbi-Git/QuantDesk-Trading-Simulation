# QuantDesk — Notes méthodologiques pour le rapport (ML00–ML06)
Ce document distingue références scientifiques, conventions de marché et choix expérimentaux. Les références justifient les familles de méthodes, pas les hyperparamètres exacts du projet. Les résultats et paramètres doivent être mis à jour après validation hors échantillon et migration des données.

## 1. Données et information disponible
Source de recherche : Boris Marjanovic, Huge Stock Market Dataset, Kaggle (https://www.kaggle.com/datasets/borismarjanovic/price-volume-data-for-all-us-stocks-etfs). Les 8 actifs retenus (AAPL, MSFT, JPM, SPY, QQQ, GLD, TLT, XLE) permettent d'examiner actions, indices actions, or et obligations. Ils ne constituent pas un univers point-in-time représentatif. Période alignée : 2007-01-03 à 2017-11-10. Prix ajustés déclarés par le fournisseur, non vérifiés indépendamment. 2735 prix alignés, 2733 rendements valides après exclusion du premier prix sans rendement et des deux fins d'intervalle 2011-02-17 et 2011-02-18. Le calendrier XNYS de exchange_calendars est une référence logicielle, pas une vérification indépendante.
Le dataset est temporaire pour la recherche. Le futur adaptateur doit fournir prix strictement positifs, identifiants, calendrier, dates et heures de disponibilité, devise et traitement des opérations sur titres cohérents. Ne pas remplir un trou par un rendement zéro. Remplacement des données implique recalcul des moments, réentraînement, réévaluation, contrôle des biais et versionnage; pas uniquement changement d'URL. Le code ML05 suppose des séances actions US et un univers aligné: A=252 et fenêtres 5/21/63 ne sont pas universelles (crypto 24/7 par exemple).

## 2. Formules financières
Notation : P[t,i] prix ajusté de l'actif i à la clôture t; r[t,i]=P[t,i]/P[t-1,i]-1 rendement simple sur une séance attendue. g[t,i]=ln(1+r[t,i]) rendement logarithmique; additif dans le temps. T nombre de rendements valides; A=252 séances/an (convention approximative US); n nombre d'actifs.
- mu_i=A/T * sum_t r[t,i], moyenne arithmétique annualisée, estimation et non rendement garanti.
- Sigma_ij=A/(T-1) * sum_t (r[t,i]-mean_i)*(r[t,j]-mean_j), covariance annualisée, avec mean_i moyenne quotidienne.
- sigma_i=sqrt(Sigma_ii), volatilité annualisée historique; C_ij=Sigma_ij/(sigma_i*sigma_j) pour variances non nulles.
- mu_p=w^T mu; sigma_p=sqrt(w^T Sigma w), w poids de début d'intervalle, somme w=1. Référence Markowitz (1952).
- Sharpe=(mu_p-r_f)/sigma_p; r_f=0.03 hypothèse annuelle constante, non série de taux historiques; ratio non défini si volatilité nulle.
- V_t=V_(t-1)(1+r_p,t), DD_t=V_t/max_(s<=t)V_s-1, MDD=min_t DD_t; CAGR=(V_T/V_0)^(1/Y)-1 où Y durée en années civiles.
- RC_i=w_i*(Sigma w)_i/sigma_p; part de risque=RC_i/sigma_p. Contributions signées, somme RC_i=sigma_p.
- HHI=sum_i w_i^2; nombre effectif=1/HHI. Turnover à sens unique=0.5 sum_i |w_new_i-w_old_i| pour portefeuilles totalement investis.
- Optimisation ML02/03 : w_i>=0, w_i<=0.40, somme w=1. Cap 40% choisi pour limiter concentration; pas une règle réglementaire. Minimum variance min w^T Sigma w; max return max w^T mu; cible mu_p>=m; Markowitz max mu_p-lambda/2*variance (lambda=3 ML02, 10 profil équilibré ML03, choix illustratifs); croissance max mu_p sous variance<=b^2 (b=0.20 par défaut); Sharpe positif max (mu_p-r_f)/sigma_p.
- PCA correlation : Z=(r-mean)/sample_std; C=Z^T Z/(T-1)=V Lambda V^T; lambda_j valeurs propres, v_j vecteurs propres, variance expliquée lambda_j/sum lambda. Seuil 90% descriptif. d_ij=sqrt((1-C_ij)/2); K-means K=3 par défaut, non optimal démontré; HRP utilise hiérarchie et répartition inverse des variances de sous-groupes. Projection plafonnée est distincte de HRP standard.

## 3. ML05 — cible et features
H=21 séances futures (environ un mois boursier), A=252 (approximation), n_fenetre=5/21/63 (semaine/mois/trimestre). À la clôture t :
y[t,i]=sqrt(A/H * sum_{k=1..H} r[t+k,i]^2).
Mesure RMS annualisée sur rendements simples quotidiens, non écart-type centré ni estimateur intrajournalier de variance réalisée. Les travaux d'Andersen et al. fondent le principe de variation réalisée; Corsi justifie l'intérêt multi-horizon (HAR-RV originel 1/5/22, non reproduit à l'identique). La règle racine du temps pour une variance de somme suppose notamment absence d'autocorrélation et variance stable; ici A sert aussi à définir une unité de mesure.
Features exactes :
- rv5, rv21, rv63 = sqrt(A/n * sum_{k=0..n-1} r[t-k,i]^2). Persistance du risque à plusieurs échelles.
- momentum5, momentum21, momentum63 = product_{k=0..n-1}(1+r[t-k,i])-1. Tendance passée; utilité prédictive à vérifier.
- downside21=sqrt(A/21*sum min(r[t-k,i],0)^2). Intensité des baisses; pas une semi-variance autour de la moyenne.
- market_rv21=RV21 calculé sur r_market,t=(1/n) sum_i r[t,i]. Proxy équipondéré de l'univers, pas VIX ni indice de marché officiel.
Toutes les features connues jusqu'à t, cible strictement après t. Fenêtres contenant un trou rejetées; dates de prédiction espacées de H séances pour éviter le chevauchement des cibles. Features peuvent se chevaucher; actifs à une date ne sont pas IID.
Trois modèles partagés entre actifs, sans identifiant d'actif en feature. Ridge standardisé alpha=10 (régularisation L2), RF 150 arbres profondeur 5, feuilles >=8, seed 42; HistGradientBoosting 100 itérations, 7 feuilles max, feuilles >=12, L2=1, early_stopping=False, seed 42. Paramètres fixes pour un premier benchmark, choisis pour limiter complexité, pas optimisés. Ridge: somme des carrés des erreurs sur log cible + alpha somme beta_j^2; RF moyenne des arbres; boosting addition de corrections eta*h_m. z=ln(max(y,1e-8)); prédiction yhat=exp(zhat); plancher évite ln(0), transformation positive, ne garantit pas E[y|X].
Baselines persistence21=rv21 et persistence63=rv63; comparer aussi HAR-style et EWMA/GARCH lors de validation si temps disponible. Split chronologique 60/20/20 par date, purge des labels traversant la frontière; choix sur MAE validation, refit avec labels connus avant test. MAE=mean(|yhat-y|), RMSE=sqrt(mean((yhat-y)^2)), Bias=mean(yhat-y). Multiplication par 100 pour points de pourcentage. Un seul holdout ne prouve ni significativité ni performance d'allocation.

## 4. ML06 — explications
Soit f(x) la sortie de volatilité annualisée (après exp). B fond de référence empirique choisi uniquement dans les données d'entraînement pré-test. v(S)=1/|B| sum_{b in B} f(x_S,b_{not S}). Pour M=8 features,
phi_i=sum_{S subset F\{i}} |S|!(M-|S|-1)!/M! * (v(S union {i})-v(S)).
phi_0=v(empty)=mean_B f(b); f(x)=phi_0+sum_i phi_i. Exact pour ce jeu à 256 coalitions, vérifié contre SHAP ExactExplainer pour une observation. Importance globale=mean(|phi_i|) sur l'échantillon expliqué; signe local et amplitude ne prouvent ni causalité ni fiabilité. Les features corrélées peuvent créer des combinaisons masquées irréalistes. Affichage en pp=100*phi_i, jamais confondus avec pourcentages relatifs.
Background 8 dates complètes et échantillon test 5 dates complètes: compromis calcul/représentativité, paramétrable. Pas une explication en temps réel.

## 5. Références vérifiées et rôle
- CME Group, Volatility Update (2010), convention 21/252: https://www.cmegroup.com/content/dam/cmegroup/education/files/Volatility_Update_0710.pdf
- Markowitz, H. (1952). Portfolio Selection. Journal of Finance 7(1), 77–91. https://doi.org/10.1111/j.1540-6261.1952.tb01525.x
- Andersen, T.G., Bollerslev, T., Diebold, F.X., Labys, P. (2003). Modeling and Forecasting Realized Volatility. Econometrica 71(2), 579–625. https://doi.org/10.1111/1468-0262.00418
- Corsi, F. (2009). A Simple Approximate Long-Memory Model of Realized Volatility. Journal of Financial Econometrics 7(2), 174–196. https://doi.org/10.1093/jjfinec/nbp001
- Hoerl, A.E., Kennard, R.W. (1970). Ridge Regression: Biased Estimation for Nonorthogonal Problems. Technometrics. https://doi.org/10.1080/00401706.1970.10488634
- Breiman, L. (2001). Random Forests. Machine Learning 45, 5–32. https://doi.org/10.1023/A:1010933404324
- Lundberg, S.M., Lee, S.-I. (2017). A Unified Approach to Interpreting Model Predictions. NeurIPS. https://proceedings.neurips.cc/paper/2017/hash/8a20a8621978632d76c43dfd28b67767-Abstract.html
- SHAP ExactExplainer documentation: https://shap.readthedocs.io/en/stable/generated/shap.ExactExplainer.html
Les bibliographies détaillées pour Sharpe, PCA, clustering, HRP et boosting pourront être complétées avec leurs publications originales. Les citations ne sont pas la preuve que nos paramètres sont optimaux.

## 6. À faire avant la soutenance
Validation chronologique répétée, comparaison des fenêtres et hyperparamètres uniquement sur validation, modèle gelé avant test, robustesse hors échantillon, turnover/coûts, migration point-in-time, contrôle du risque de fuite de données. Interface utilisateur : horizon clair, risque annualisé vs perte, résultats historiques, explication simple puis volet technique facultatif. Aucune recommandation réelle ni ordre automatique.
