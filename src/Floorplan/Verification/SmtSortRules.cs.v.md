# Floorplan/Verification/SmtSortRules

Z3-proved mappings from Floorplan/C# types and contract operators to SMT-LIB2 sort and operator names.

## Permissions
- Only: `pure`

## Behavior

### `MapTypeNameToSort(typeName: string) -> string`

Maps a Floorplan or C# type name to `"Bool"`, `"Int"`, `"Real"`, `"String"`, or `""` when unsupported.

- When `typeName == "bool" or typeName == "Boolean" or typeName == "System.Boolean"`, returns `result == "Bool"`
- When `typeName == "decimal" or typeName == "Decimal" or typeName == "System.Decimal"`, returns `result == "Real"`
- When `typeName == "string" or typeName == "String" or typeName == "System.String"`, returns `result == "String"`
- When `typeName == "int" or typeName == "long" or typeName == "i32" or typeName == "i64" or typeName == "Int32" or typeName == "Int64"`, returns `result == "Int"`
- Returns `result == "Bool" or result == "Int" or result == "Real" or result == "String" or result == ""`

| typeName | returns |
| --- | --- |
| "bool" | "Bool" |
| "int" | "Int" |
| "long" | "Int" |
| "i32" | "Int" |
| "i64" | "Int" |
| "decimal" | "Real" |
| "string" | "String" |
| "text" | "" |
| "Guid" | "" |

### `UnaryOperatorSymbol(op: ContractUnaryOp) -> string`

Maps a contract unary operator to its SMT-LIB2 operator token.

- When `op == ContractUnaryOp.Negate`, returns `result == "-"`
- When `op == ContractUnaryOp.Not`, returns `result == "not"`

| op | returns |
| --- | --- |
| Negate | "-" |
| Not | "not" |

### `BinaryOperatorSymbol(op: ContractBinaryOp) -> string`

Maps a contract binary operator to its SMT-LIB2 operator token.

- When `op == ContractBinaryOp.Add`, returns `result == "+"`
- When `op == ContractBinaryOp.Subtract`, returns `result == "-"`
- When `op == ContractBinaryOp.Multiply`, returns `result == "*"`
- When `op == ContractBinaryOp.Divide`, returns `result == "fp_div"`
- When `op == ContractBinaryOp.Modulo`, returns `result == "fp_rem"`
- When `op == ContractBinaryOp.Equal`, returns `result == "="`
- When `op == ContractBinaryOp.LessThan`, returns `result == "<"`
- When `op == ContractBinaryOp.LessOrEqual`, returns `result == "<="`
- When `op == ContractBinaryOp.GreaterThan`, returns `result == ">"`
- When `op == ContractBinaryOp.GreaterOrEqual`, returns `result == ">="`
- When `op == ContractBinaryOp.And`, returns `result == "and"`
- When `op == ContractBinaryOp.Or`, returns `result == "or"`
- When `op == ContractBinaryOp.Implies`, returns `result == "=>"`

| op | returns |
| --- | --- |
| Add | "+" |
| Divide | "fp_div" |
| Modulo | "fp_rem" |
| Equal | "=" |
| Implies | "=>" |
