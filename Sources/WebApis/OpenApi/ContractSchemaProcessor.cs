using System.Reflection;
using NJsonSchema;
using NJsonSchema.Generation;

namespace WebApis.OpenApi;

// Đánh required/nullable cho schema theo kiểu C#:
// - Response (DTO Application): field không nullable luôn có mặt; API ghi cả giá trị
//   null nên key nullable luôn xuất hiện -> cũng required với nullable: true, để FE
//   sinh `T | null` thay vì `T | undefined`. Kiểm chứng bằng response thật ở
//   OpenApiRequiredResponseIntegrationTests.
// - Request: chỉ áp các override validator (không suy từ nullability) để không mâu
//   thuẫn với rule FluentValidation (ví dụ default-session-minutes là optional).
public sealed class ContractSchemaProcessor : ISchemaProcessor
{
    private static readonly NullabilityInfoContext Nullability = new();

    public void Process(SchemaProcessorContext context)
    {
        var type = context.ContextualType.Type;
        var schema = context.Schema;
        if (type is null || schema is null)
            return;

        if (OpenApiContract.IsRequestType(type))
        {
            ApplyRequestOverrides(type, schema);
            return;
        }

        var authored = OpenApiContract.IsAuthoredType(type);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0)
                continue;
            if (!schema.Properties.TryGetValue(OpenApiContract.JsonName(property.Name), out var propertySchema))
                continue;
            if (!IsNullable(property) || authored)
                propertySchema.IsRequired = true;
        }
    }

    private static void ApplyRequestOverrides(Type type, JsonSchema schema)
    {
        if (!OpenApiContract.RequestRequiredOverrides.TryGetValue(type.Name, out var requiredProperties))
            return;
        foreach (var propertyName in requiredProperties)
        {
            if (!schema.Properties.TryGetValue(OpenApiContract.JsonName(propertyName), out var propertySchema))
                continue;
            propertySchema.IsNullableRaw = false;
            propertySchema.IsRequired = true;
        }
    }

    private static bool IsNullable(PropertyInfo property)
    {
        var propertyType = property.PropertyType;
        if (propertyType.IsValueType)
            return Nullable.GetUnderlyingType(propertyType) is not null;
        return Nullability.Create(property).ReadState == NullabilityState.Nullable;
    }
}
