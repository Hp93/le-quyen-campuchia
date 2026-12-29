# Agents instructions

## Database

- Add a numbered SQL migration under `/src/Database/migrations/` for each schema change. Apply it to the previous release schema during verification.
- Update `document/database-schema.md` in the same change as any database schema change. Keep the documented tables, columns, relationships, constraints and indexes in sync with the schema definition.
- Assess expected row growth and storage impact for every new table. Where pruning is needed, document the retention rules and which records must be preserved in `document/database-schema.md`. Treat how pruning is carried out as an implementation decision.
- Monetary amount column's name should not contains currency subfix. Store the numeric amount only. If system uses single currency, assume that's the currency. If system supports multiple currency, add a `Currency` column. For example, if the column stores amount, and system uses VND, then the name should be `Amount`, not `AmountVND`.

## C# style

Apply these rules when writing or editing C# anywhere in this repository.

- Put exactly one blank line between consecutive statements inside a block. Local variable declarations count as statements.
- Keep the lines of a single multiline statement together. For example, keep a method call and its argument lines together.
- Put exactly two blank lines between distinct groups of logic, such as between the last public method and the first private method.
- Place public methods at the top of the class and private methods at the bottom.
- In classes with many methods, use named `#region` and `#endregion` directives where they help group methods by business responsibility or access modifier. Preserve the public-before-private order.

## UI layout

- Follow the [Campuchia brand guidelines](branding/README.md) for all UI changes, including sign-in, host and guest pages. Reuse the palette variables in `src/Campuchia/wwwroot/editor.css` and keep the served logo and icons in sync with `branding/`.

- Separate modal headers, bodies, and footers with consistent padding or margins. Consider a subtle border between these regions when it helps distinguish them.
- In general, use whitespace to separate sections within body.
