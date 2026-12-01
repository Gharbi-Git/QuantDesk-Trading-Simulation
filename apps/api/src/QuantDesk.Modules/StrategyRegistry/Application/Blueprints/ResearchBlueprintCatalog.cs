
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Blueprints;

public sealed class ResearchBlueprintCatalog
    : IResearchBlueprintCatalog
{
    private static readonly IReadOnlyList<ResearchBlueprintDefinition>
        Definitions = Array.AsReadOnly(
            new[]
            {
                CreateBlank(),
                CreateExploratory(),
                CreateModular(),
                CreateExperiment(),
                CreatePipeline()
            });

    public IReadOnlyList<ResearchBlueprintDefinition>
        ListActive()
    {
        return Definitions;
    }

    public ResearchBlueprintDefinition? Find(
        string? identifier,
        string? version)
    {
        return Definitions.FirstOrDefault(
            definition =>
                string.Equals(
                    definition.Identifier,
                    identifier,
                    StringComparison.Ordinal) &&
                string.Equals(
                    definition.Version,
                    version,
                    StringComparison.Ordinal));
    }

    private static ResearchBlueprintNodeDefinition File(
        string path,
        string description)
    {
        return new ResearchBlueprintNodeDefinition(
            path,
            WorkspaceNodeKind.File,
            description);
    }

    private static ResearchBlueprintNodeDefinition Folder(
        string path,
        string description)
    {
        return new ResearchBlueprintNodeDefinition(
            path,
            WorkspaceNodeKind.Folder,
            description);
    }

    private static ResearchBlueprintDefinition CreateBlank()
    {
        return new ResearchBlueprintDefinition(
            selection: ResearchBlueprintSelection.Create(
                "blank",
                "1.0"),

            displayName: "Blank Workspace",

            description:
                "Start with an empty workspace and define "
                + "your own research methodology and architecture.",

            complexity:
                ResearchBlueprintComplexity.Unrestricted,

            recommendedApplications:
            [
                "Independent quantitative research",
                "Custom research architectures",
                "Existing research implementations"
            ],

            methodology:
            [
                "Define the research objective.",
                "Choose an appropriate workspace structure.",
                "Implement and validate the research methodology."
            ],

            nodes:
                Array.Empty<ResearchBlueprintNodeDefinition>(),

            suggestedEntryPoint: null);
    }

    private static ResearchBlueprintDefinition CreateExploratory()
    {
        return new ResearchBlueprintDefinition(
            selection: ResearchBlueprintSelection.Create(
                "exploratory",
                "1.0"),

            displayName: "Exploratory Research",

            description:
                "A lightweight workspace for investigating "
                + "financial hypotheses, exploring market data "
                + "and conducting statistical research.",

            complexity:
                ResearchBlueprintComplexity.Lightweight,

            recommendedApplications:
            [
                "Financial data exploration",
                "Return distribution analysis",
                "Statistical hypothesis testing",
                "Correlation and dependence analysis",
                "Exploratory factor research",
                "Econometric studies"
            ],

            methodology:
            [
                "Define a measurable research question.",
                "Identify relevant datasets and their limitations.",
                "Explore data quality and statistical properties.",
                "Formulate a testable hypothesis.",
                "Conduct statistical analysis.",
                "Evaluate findings, uncertainty and limitations."
            ],

            nodes:
            [
                File(
                    "README.md",
                    "Document the research question, assumptions, "
                    + "data requirements and findings."),

                Folder(
                    "research",
                    "Exploratory research and hypothesis testing."),

                File(
                    "research/explore.py",
                    "Explore authorized datasets and their "
                    + "statistical characteristics."),

                File(
                    "research/hypothesis.py",
                    "Implement hypothesis tests and "
                    + "statistical validation."),

                Folder(
                    "utils",
                    "Reusable numerical and data-processing "
                    + "helper functions."),

                File(
                    "requirements.txt",
                    "Document requested Python dependencies.")
            ],

            suggestedEntryPoint:
                "research/explore.py");
    }

    private static ResearchBlueprintDefinition CreateModular()
    {
        return new ResearchBlueprintDefinition(
            selection: ResearchBlueprintSelection.Create(
                "modular",
                "1.0"),

            displayName: "Modular Quantitative Research",

            description:
                "Separate quantitative models, data processing, "
                + "signals, portfolio construction, risk and "
                + "evaluation into reusable research modules.",

            complexity:
                ResearchBlueprintComplexity.Intermediate,

            recommendedApplications:
            [
                "General quantitative research",
                "Financial engineering",
                "Systematic investment research",
                "Derivative pricing",
                "Portfolio optimization",
                "Quantitative risk modeling"
            ],

            methodology:
            [
                "Define the financial problem and assumptions.",
                "Identify required datasets and transformations.",
                "Separate mathematical responsibilities into modules.",
                "Implement and test numerical components independently.",
                "Integrate the relevant research components.",
                "Evaluate numerical accuracy and financial behavior.",
                "Document robustness, uncertainty and limitations."
            ],

            nodes:
            [
                File(
                    "README.md",
                    "Explain the research objectives, methodology "
                    + "and module responsibilities."),

                File(
                    "main.py",
                    "Researcher-controlled entry point for "
                    + "coordinating the research modules."),

                Folder(
                    "config",
                    "Research parameters and configuration."),

                Folder(
                    "src",
                    "Reusable quantitative research source code."),

                File(
                    "src/__init__.py",
                    "Initialize the research source package."),

                Folder(
                    "src/data",
                    "Authorized dataset access, transformations "
                    + "and data quality checks."),

                Folder(
                    "src/models",
                    "Mathematical, statistical and "
                    + "computational models."),

                Folder(
                    "src/signals",
                    "Factors, indicators and quantitative signals."),

                Folder(
                    "src/portfolio",
                    "Portfolio construction, allocation "
                    + "and optimization methods."),

                Folder(
                    "src/risk",
                    "Risk measurement, exposure analysis "
                    + "and research constraints."),

                Folder(
                    "src/evaluation",
                    "Performance evaluation, backtesting "
                    + "and robustness checks."),

                Folder(
                    "tests",
                    "Numerical correctness and regression tests."),

                File(
                    "requirements.txt",
                    "Document requested Python dependencies.")
            ],

            suggestedEntryPoint: "main.py");
    }

    private static ResearchBlueprintDefinition CreateExperiment()
    {
        return new ResearchBlueprintDefinition(
            selection: ResearchBlueprintSelection.Create(
                "experiment",
                "1.0"),

            displayName: "Experiment-Driven Research",

            description:
                "Organize reproducible quantitative experiments "
                + "around explicit hypotheses, configurations, "
                + "model comparisons and validation procedures.",

            complexity:
                ResearchBlueprintComplexity.Advanced,

            recommendedApplications:
            [
                "Machine learning research",
                "Model calibration",
                "Monte Carlo simulation",
                "Sensitivity analysis",
                "Hyperparameter research",
                "Model comparison",
                "Stochastic modeling"
            ],

            methodology:
            [
                "State the research hypothesis.",
                "Define comparable experiment configurations.",
                "Record dataset versions and random seeds.",
                "Implement reusable mathematical models.",
                "Select appropriate comparison metrics.",
                "Conduct controlled numerical experiments.",
                "Validate robustness and out-of-sample behavior.",
                "Document findings and reproducibility conditions."
            ],

            nodes:
            [
                File(
                    "README.md",
                    "Document hypotheses, experimental design "
                    + "and reproducibility requirements."),

                Folder(
                    "experiments",
                    "Independently executable research experiments."),

                File(
                    "experiments/experiment_001.py",
                    "Entry point for the first controlled "
                    + "research experiment."),

                Folder(
                    "configs",
                    "Experiment parameters and configurations."),

                Folder(
                    "src",
                    "Reusable experimental research components."),

                Folder(
                    "src/models",
                    "Reusable mathematical and numerical models."),

                Folder(
                    "src/metrics",
                    "Evaluation metrics and comparative statistics."),

                Folder(
                    "src/validation",
                    "Robustness tests and out-of-sample evaluation."),

                Folder(
                    "tests",
                    "Numerical correctness and reproducibility tests."),

                File(
                    "requirements.txt",
                    "Document requested Python dependencies.")
            ],

            suggestedEntryPoint:
                "experiments/experiment_001.py");
    }

    private static ResearchBlueprintDefinition CreatePipeline()
    {
        return new ResearchBlueprintDefinition(
            selection: ResearchBlueprintSelection.Create(
                "pipeline",
                "1.0"),

            displayName: "Research Pipeline",

            description:
                "Organize repeatable quantitative workflows "
                + "into explicitly separated computational stages.",

            complexity:
                ResearchBlueprintComplexity.Advanced,

            recommendedApplications:
            [
                "Systematic quantitative research",
                "Factor modeling",
                "Repeated model estimation",
                "Data transformation workflows",
                "Sequential numerical experiments"
            ],

            methodology:
            [
                "Define the research inputs and required outputs.",
                "Prepare and validate authorized input data.",
                "Construct explanatory variables or factors.",
                "Estimate, calibrate or train the selected models.",
                "Evaluate numerical and financial performance.",
                "Test robustness and generalization.",
                "Record parameters and dataset versions."
            ],

            nodes:
            [
                File(
                    "README.md",
                    "Explain the computational workflow, "
                    + "stage responsibilities and assumptions."),

                File(
                    "pipeline.py",
                    "Researcher-controlled Python entry point "
                    + "for coordinating computational stages."),

                Folder(
                    "stages",
                    "Independent computational research stages."),

                File(
                    "stages/prepare.py",
                    "Load authorized inputs, validate observations "
                    + "and prepare research data."),

                File(
                    "stages/features.py",
                    "Construct explanatory variables, factors "
                    + "and other model inputs."),

                File(
                    "stages/fit.py",
                    "Estimate, calibrate or train research models."),

                File(
                    "stages/evaluate.py",
                    "Evaluate model behavior, numerical accuracy "
                    + "and research performance."),

                Folder(
                    "configs",
                    "Pipeline parameters and configuration."),

                Folder(
                    "tests",
                    "Numerical tests and stage-level validation."),

                File(
                    "requirements.txt",
                    "Document requested Python dependencies.")
            ],

            suggestedEntryPoint: "pipeline.py");
    }
}
