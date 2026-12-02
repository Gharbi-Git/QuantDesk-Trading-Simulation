namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

public enum ResearchProjectTemplate
{
    Blank = 1,

    // Retained for existing project compatibility.
    Momentum = 2,
    Options = 3,

    // Methodology-oriented research blueprints.
    Exploratory = 4,
    Modular = 5,
    Experiment = 6,
    Pipeline = 7
}