# Repository instructions

## C# style

Apply these rules when writing or editing C# anywhere in this repository.

- Put exactly one blank line between consecutive statements inside a block. Local variable declarations count as statements.
- Keep the lines of a single multiline statement together. For example, keep a method call and its argument lines together.
- Put exactly two blank lines between distinct groups of logic, such as between the last public method and the first private method.
- Place public methods at the top of the class and private methods at the bottom.
- In classes with many methods, use named `#region` and `#endregion` directives where they help group methods by business responsibility or access modifier. Preserve the public-before-private order.
