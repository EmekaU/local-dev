# localdev

localdev is a command line tool that runs your application and the AWS services it depends on entirely on your own machine. You describe your project in a single YAML file, and the tool builds your containers, starts your databases, creates your S3 buckets, SQS queues, and SNS topics inside [LocalStack](https://localstack.cloud), connects everything to the right Docker networks, and writes out environment files that your application can read.

The reason this tool exists is that developing against a real AWS account is slow and costs money. Every deploy to a development environment takes minutes, and every idle database or forgotten queue shows up on the bill. With localdev, the same services run locally in Docker, the AWS pieces are served by LocalStack, and your application reads the same environment variable names it would read in a deployed environment, so the code you write locally is the code you deploy. This is a development tool only, and it is not meant to run anything in production.

## Requirements

You need Docker running on your machine, through Docker Desktop, Colima, Rancher Desktop, or OrbStack, and you need the .NET 9 SDK to build the tool. The tool finds your Docker socket on its own, and it respects the `DOCKER_HOST` environment variable if you have one set.

## Building

Clone the repository and publish the executable, then put it somewhere on your PATH.

```
git clone https://github.com/EmekaU/local-dev.git
cd local-dev
dotnet publish localdev/localdev.csproj -c Release -o ./dist
```

## Getting started

From the root of your project, run `localdev init`. This asks for a project name and writes a starter configuration to `.localdev/config.yaml`, along with a `.dockerignore` that keeps build contexts small. Open the configuration and describe your services. A small but complete example looks like this:

```yaml
project: my-app

ecs:
  - name: api
    dockerfile: ./Dockerfile
    port: 8080
    depends_on:
      - primary-db
      - uploads-bucket

datastores:
  - type: aurora-mysql
    version: "8.0"
    name: primary-db
    schema: ./db/schema.sql

resources:
  s3:
    - name: uploads-bucket
      param_name: UploadsBucketName
  sqs:
    - name: task-queue
      param_name: TaskQueueUrl
      dlq: true
```

Then run `localdev up`. The tool starts LocalStack if it is not already running, builds your image, starts MySQL, waits for it to accept connections, applies your schema file, creates the bucket and the queue, and writes two environment files into your project root. When it finishes, your API is reachable at `localhost:8080`, and running `localdev ps` shows you everything that is up.

## Commands

| Command | What it does |
|---------|--------------|
| `up` | Brings the project to the state described in the config. Safe to run repeatedly. |
| `down` | Stops and removes everything belonging to this project. |
| `ps` | Shows the current state of your services and resources. `ps --all` covers every project on the machine, and `ps -o json` prints machine-readable output. |
| `recreate` | Runs `down` and then `up`, for when you want a clean start. |
| `doctor` | Checks that Docker is reachable and that your configuration is valid. |
| `clean` | Removes every container, network, and volume that localdev has ever created, across all projects. |
| `init` | Writes a starter configuration for a new project. |
| `help` | Describes any command in more detail. |

## Configuration

The `ecs` section lists your long-running containers. Each entry names a Dockerfile, and may declare a port, environment variables, volumes, an HTTP health endpoint, and dependencies on other components. The port you declare is published on localhost at that same number, so if you write `port: 8080` your service is at `localhost:8080` and stays there across restarts.

The `datastores` section lists your databases. You declare them by the AWS service name you use in production, and localdev runs the matching open source engine in Docker:

| Declared type | What actually runs |
|---------------|--------------------|
| `aurora-mysql`, `rds-mysql` | MySQL |
| `aurora-postgres`, `rds-postgres` | PostgreSQL |
| `rds-mariadb` | MariaDB |
| `documentdb` | MongoDB |
| `elasticache-redis` | Redis |
| `elasticache-memcached` | Memcached |
| `keyspaces` | Cassandra |

The local engine is not the managed AWS service, so features that only exist in the managed version, such as IAM database authentication or Aurora reader endpoints, are not available locally. For MySQL, MariaDB, and PostgreSQL you can point the `schema` field at a SQL file and it will be applied once the database is ready to accept connections. Write the file so it can run more than once, for example with `CREATE TABLE IF NOT EXISTS`, because it is applied again whenever the database container is created fresh.

The `resources` section lists S3 buckets, SQS queues, and SNS topics, which are created inside LocalStack. Each resource takes a `param_name`, which is the environment variable name your application already uses for it in production. A queue can also set `dlq: true` to get a dead letter queue wired up next to it.

There is also a `lambdas` section for container-based Lambda functions. Each function is built from its own Dockerfile, registered in LocalStack under a project-scoped name, and can be triggered by S3 events, SQS queues, and SNS topics declared in the same file. Like services, a function is rebuilt and replaced when its code or its configuration changes, and it is removed when the project goes down. Events of type `api` are accepted in the configuration but are not wired to anything yet.

## The environment files

After every `up`, localdev writes two files into your project root. `.env` is for programs running on your machine, so databases appear as `localhost` with their published ports and LocalStack appears as `http://localhost:4566`. `.env.container` is for code running inside a container, so databases appear under their service names and LocalStack appears as `http://localstack:4566`. Both files contain the same variable names, including your `param_name` entries, connection strings for each database, and dummy AWS credentials that LocalStack accepts. These files are regenerated on every `up`, so they should not be committed to version control.

## How it behaves

The configuration file describes the state you want, and every run of `up` moves the machine toward it. Nothing is stored between runs; the tool reads the current state from Docker and LocalStack each time, which means it recovers cleanly if a container was stopped by hand or the machine was rebooted. When you change a service's source code, the next `up` rebuilds the image and replaces only that container. When you change a service's configuration, such as its port or environment variables, the same thing happens. Services that have not changed are left alone, so a run where nothing changed takes about a second.

One LocalStack container is shared by every project on the machine, and it stops on its own when the last project goes down. Resources are namespaced per project inside LocalStack, so two projects can each have a bucket called `uploads-bucket` without interfering with one another.

Database data lives only inside the database container. Running `down` removes the container and the data with it, and the next `up` starts fresh and applies your schema again. This keeps environments reproducible, but it does mean you should not keep anything in a local database that you are not prepared to lose.

## Status

The core of the tool, meaning services, databases, schema application, S3, SQS, SNS, Lambda functions with their triggers, and the environment file generation, is working and tested. API gateway style events for Lambda are the one declared feature that is not implemented yet. The project is young and the configuration format may still change.
