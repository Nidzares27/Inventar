using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Inventar.Utils;

public sealed class RabatModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext context)
    {
        var value = context.ValueProvider.GetValue(context.ModelName);
        if (value == ValueProviderResult.None)
            return Task.CompletedTask;

        context.ModelState.SetModelValue(context.ModelName, value);
        var text = value.FirstValue;
        if (string.IsNullOrWhiteSpace(text))
        {
            context.Result = ModelBindingResult.Success(null);
            return Task.CompletedTask;
        }

        if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var amount) &&
            amount >= 0m && amount <= 100m && decimal.Round(amount, 2) == amount)
            context.Result = ModelBindingResult.Success(amount);
        else
            context.ModelState.TryAddModelError(context.ModelName, "Enter a discount between 0 and 100 with at most two decimal places.");

        return Task.CompletedTask;
    }
}
