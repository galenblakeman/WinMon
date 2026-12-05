# Separate user guides

## Design

Keep `docs/USER-GUIDE.md` as the product chooser and as a compatibility page for links to the former combined guide. Give each separately distributed product one owner page: `docs/APP.md`, `docs/CLI.md`, and `docs/MCP.md`. Put installation and update instructions with the product they affect. Link to another guide when a workflow crosses products, such as reading desktop archives from the CLI or opening an incident in MCP.

Move source builds and verification out of the MCP user guide and into `docs/DEVELOPMENT.md`. Preserve the old guide's section anchors with direct links to their new locations. Update active README and example-gallery links to the new pages so the compatibility page is only for older bookmarks.

## Landed

The desktop and terminal sections were split from the former combined guide without removing their user instructions. The MCP page gained peer navigation and a product-specific installation section; its build and verification section moved to the developer guide. The README and example-gallery entry points now link directly to the owning guide. The former guide remains a product chooser with its previous section anchors.