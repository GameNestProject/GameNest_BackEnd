using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GameNest_BackEnd.Migrations
{
    /// <inheritdoc />
    public partial class HideExistingLibraries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Libraries were never visible to others, but the flag defaulted to true. Now that it takes effect,
            // every existing library starts private and its owner decides whether to open it.
            migrationBuilder.Sql("""UPDATE "Users" SET "IsLibraryPublic" = FALSE WHERE "IsLibraryPublic";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous values are not kept; leaving libraries private is the safe direction.
        }
    }
}
