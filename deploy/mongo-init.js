// The official MongoDB image invokes this only on an empty data volume.
const database = db.getSiblingDB("shyhorse");
database.createUser({
    user: "shyhorse",
    pwd: process.env.MATOU_DB_PASSWORD,
    roles: [{ role: "readWrite", db: "shyhorse" }]
});
